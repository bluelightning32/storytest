using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

using Delightful.StoryTest.Extensions;

using OpenTK;
using OpenTK.Graphics.Egl;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Creates and manages a headless OpenGL context and backing
/// <see cref="GameWindowNative"/> simulating
/// <c>ClientProgram.AttemptToOpenWindow</c> (<c>new GameWindowNative(...)</c>),
/// so <c>TestClient</c> can run Vintage Story's real
/// <see cref="ClientPlatformWindows"/>, <c>RenderAPIGame</c>,
/// <c>InventoryItemRenderer</c>, and GLSL shaders without a display server or
/// visible window.</para>
///
/// <para>Backend selection order:</para>
/// <list type="number">
/// <item><description>Linux primary: Mesa EGL surfaceless via Vintage Story's
/// shipped <see cref="Egl"/> wrapper (<c>OpenTK.Graphics.dll</c>), backed by a
/// <c>width × height</c> <see cref="Egl.CreatePbufferSurface"/> so OpenGL
/// framebuffer <c>0</c> exists on both the host GPU and CPU <c>llvmpipe</c>,
/// paired with a GLFW <see cref="Platform.Null"/>
/// <see cref="ContextAPI.NoAPI"/> <see cref="GameWindowNative"/> shell so
/// <see cref="ClientPlatformWindows.window"/> works without OSMesa or a display
/// server. The <c>EGLDisplay</c> is cached per process so additional clients
/// create contexts in milliseconds.</description></item>
/// <item><description>Non-Linux fallback (Windows / macOS): borderless hidden
/// GLFW window created directly via <see cref="GLFW.CreateWindow"/> (bypassing
/// OpenTK's <see cref="NativeWindow"/> constructor, which crashes when
/// <c>GLFW.GetPrimaryMonitor()</c> is null in monitorless environments such as
/// Windows SSH Session 0) and sized with <see cref="GLFW.SetWindowSizeLimits"/>
/// + <see cref="GLFW.SetWindowSize"/> so Win32's default
/// <c>WM_GETMINMAXINFO</c> does not clamp the window or OpenGL framebuffer
/// <c>0</c> below the requested dimensions (letting
/// <c>ClientPlatformWindows.SetupDefaultFrameBuffers()</c> and
/// <c>EnumFrameBuffer.Default</c> run identically to Linux). Hidden GLFW is not
/// used on Linux because even with <c>Visible = false</c> it requires a live
/// Wayland or X11 display server; GLFW 3.4's <c>Platform.Null</c> also fails
/// under EGL and only supports OpenGL via OSMesa, which upstream Mesa removed
/// in 25.1.</description></item>
/// </list>
/// </summary>
internal class HeadlessGlContext : IDisposable {
  private enum Backend { None, Egl, Glfw }

  // EGL_PLATFORM_SURFACELESS_MESA from EGL_MESA_platform_surfaceless (not
  // defined in OpenTK.Graphics.Egl.Egl).
  private const int EglPlatformSurfacelessMesa = 0x31DD;

  /// <summary>
  /// Native signature for EGL 1.5 <c>eglGetPlatformDisplay</c> (and the older
  /// <c>eglGetPlatformDisplayEXT</c> fallback).
  /// </summary>
  /// <param name="platform">EGL platform enum selecting the display backend
  /// (for example, <see cref="EglPlatformSurfacelessMesa"/>).</param>
  /// <param name="nativeDisplay">Native platform display handle, or
  /// <see cref="Egl.DEFAULT_DISPLAY"/> when no native display is
  /// required.</param>
  /// <param name="attribList">Pointer to an <c>EGL_NONE</c>-terminated
  /// key/value attribute array, or <see cref="IntPtr.Zero"/> for
  /// defaults.</param>
  /// <returns>An <c>EGLDisplay</c> handle, or <see cref="IntPtr.Zero"/> on
  /// failure.</returns>
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate IntPtr GetPlatformDisplayDelegate(int platform,
                                                     IntPtr nativeDisplay,
                                                     IntPtr attribList);

  // Serializes one-time EGL display/config, GLFW init, and GL binding setup.
  private static readonly Lock InitLock = new();

  // Process-wide cached Mesa surfaceless EGL display handle (Linux).
  private static IntPtr s_eglDisplay;
  // Process-wide cached EGLConfig matching RGBA8 + 24-bit depth pbuffers.
  private static IntPtr s_eglConfig;
  // True once OpenTK's GL.* function pointers are loaded from
  // Egl.GetProcAddress.
  private static bool s_eglBindingsLoaded;
  // True once GLFW has been initialized with Platform.Null (Linux).
  private static bool s_nullGlfwInitialized;
  // True once OpenTK's GL.* function pointers are loaded via GLFW
  // (Windows/macOS).
  private static bool s_glfwBindingsLoaded;

  // Which headless OpenGL backend owns this instance's context and surface.
  private readonly Backend _backend;
  // This instance's offscreen EGL pbuffer surface (backing framebuffer 0 on
  // Linux).
  private IntPtr _eglSurface;
  // This instance's EGL OpenGL context handle (Linux).
  private IntPtr _eglContext;
  // Guards Dispose() idempotency and rejects MakeCurrent() after disposal.
  private bool _disposed;

  public GameWindowNative Window { get; }

  public HeadlessGlContext(int width, int height) {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

    try {
      if (OperatingSystem.IsLinux()) {
        _backend = Backend.Egl;
        InitEgl(width, height);
        Window = CreateNullPlatformWindow(width, height);
      } else {
        _backend = Backend.Glfw;
        Window = InitHiddenWindow(width, height);
      }
    } catch {
      Dispose();
      throw;
    }
  }

  /// <summary>
  /// Binds this instance's OpenGL context and default framebuffer as current on
  /// the calling thread so subsequent <c>GL.*</c> calls target it.
  /// </summary>
  /// <exception cref="ObjectDisposedException">Thrown if this context has
  /// already been disposed.</exception>
  /// <exception cref="InvalidOperationException">Thrown if
  /// <see cref="Egl.MakeCurrent"/> fails on Linux.</exception>
  public void MakeCurrent() {
    ObjectDisposedException.ThrowIf(_disposed, this);
    switch (_backend) {
    case Backend.Egl:
      if (!Egl.MakeCurrent(s_eglDisplay, _eglSurface, _eglSurface,
                           _eglContext)) {
        throw new InvalidOperationException(
            $"Egl.MakeCurrent failed ({Egl.GetError()}).");
      }
      break;
    case Backend.Glfw:
      Window.MakeCurrent();
      break;
    }
  }

  public void Dispose() {
    if (_disposed) {
      return;
    }
    _disposed = true;

    switch (_backend) {
    case Backend.Egl:
      if (s_eglDisplay != IntPtr.Zero) {
        if (_eglContext != Egl.NO_CONTEXT) {
          // Per the EGL spec, eglDestroyContext and eglDestroySurface defer
          // freeing resources while they remain current to any thread. Detach
          // first so cleanup happens immediately and no dangling context stays
          // bound on the test runner thread.
          _ = Egl.MakeCurrent(s_eglDisplay, Egl.NO_SURFACE, Egl.NO_SURFACE,
                              Egl.NO_CONTEXT);
          _ = Egl.DestroyContext(s_eglDisplay, _eglContext);
        }
        if (_eglSurface != Egl.NO_SURFACE) {
          _ = Egl.DestroySurface(s_eglDisplay, _eglSurface);
        }
      }
      _eglContext = Egl.NO_CONTEXT;
      _eglSurface = Egl.NO_SURFACE;
      Window?.Dispose();
      break;
    case Backend.Glfw:
      Window?.Context?.MakeNoneCurrent();
      Window?.Dispose();
      break;
    }
    GC.SuppressFinalize(this);
  }

  private static IntPtr GetSurfacelessDisplay() {
    // OpenTK.Graphics.Egl.Egl.GetPlatformDisplay maps DllImport("libEGL",
    // EntryPoint = "eglGetPlatformDisplayEXT"). On Linux, libEGL.so.1 is
    // provided by libglvnd (the GL Vendor-Neutral Dispatch library), which
    // exports the standardized EGL 1.5 symbol eglGetPlatformDisplay instead of
    // eglGetPlatformDisplayEXT, causing OpenTK's wrapper to throw
    // EntryPointNotFoundException. Load the EGL 1.5 entry point via
    // Egl.GetProcAddress instead and keep using OpenTK for every other EGL
    // call.
    IntPtr proc = Egl.GetProcAddress("eglGetPlatformDisplay");
    if (proc == IntPtr.Zero) {
      proc = Egl.GetProcAddress("eglGetPlatformDisplayEXT");
    }
    if (proc == IntPtr.Zero) {
      return IntPtr.Zero;
    }

    GetPlatformDisplayDelegate getPlatformDisplay =
        Marshal.GetDelegateForFunctionPointer<GetPlatformDisplayDelegate>(proc);
    return getPlatformDisplay(EglPlatformSurfacelessMesa, Egl.DEFAULT_DISPLAY,
                              IntPtr.Zero);
  }

  private void InitEgl(int width, int height) {
    try {
      lock (InitLock) {
        if (!Egl.IsSupported) {
          throw new InvalidOperationException(
              "OpenTK.Graphics.Egl reports EGL is not supported.");
        }

        if (s_eglDisplay == IntPtr.Zero) {
          IntPtr display = GetSurfacelessDisplay();
          if (display == IntPtr.Zero) {
            throw new InvalidOperationException(
                "eglGetPlatformDisplay(SURFACELESS_MESA) returned null " +
                $"({Egl.GetError()}).");
          }

          if (!Egl.Initialize(display, out _, out _)) {
            throw new InvalidOperationException(
                $"Egl.Initialize failed ({Egl.GetError()}).");
          }

          if (!Egl.BindAPI(RenderApi.GL)) {
            throw new InvalidOperationException(
                $"Egl.BindAPI(RenderApi.GL) failed ({Egl.GetError()}).");
          }

          // Simulates the desktop OpenGL default framebuffer (RGBA8 + 24-bit
          // depth) created by ClientProgram.AttemptToOpenWindow ->
          // new GameWindowNative(...) without opening a window.
          //
          // EGL_SURFACE_TYPE is a bitmask of surface kinds an EGLConfig can
          // render into: WINDOW_BIT (EGL's default if omitted) targets an OS
          // window, whereas PBUFFER_BIT targets an offscreen pixel buffer
          // (pbuffer) allocated in GPU or driver memory with no window. Because
          // Mesa's surfaceless platform has no window system, it only exposes
          // PBUFFER_BIT configs. Requesting PBUFFER_BIT lets
          // Egl.CreatePbufferSurface create an offscreen surface that acts as
          // OpenGL's default framebuffer 0 so
          // ClientPlatformWindows.LoadFrameBuffer(Default) works natively.
          int[] cfgAttribs = [
            Egl.SURFACE_TYPE, Egl.PBUFFER_BIT, Egl.RED_SIZE, 8, Egl.GREEN_SIZE,
            8, Egl.BLUE_SIZE, 8, Egl.ALPHA_SIZE, 8, Egl.DEPTH_SIZE, 24,
            Egl.RENDERABLE_TYPE, Egl.OPENGL_BIT, Egl.NONE
          ];
          IntPtr[] configs = new IntPtr[1];
          // Search display for configs matching cfgAttribs (ordered by EGL
          // preference rules), writing at most 1 matching handle into
          // configs[0] and the count found into numConfig.
          if (!Egl.ChooseConfig(display, cfgAttribs, configs, 1,
                                out int numConfig) ||
              numConfig < 1) {
            throw new InvalidOperationException(
                $"Egl.ChooseConfig failed ({Egl.GetError()}).");
          }

          s_eglDisplay = display;
          s_eglConfig = configs[0];
        }

        int[] pbufAttribs = [Egl.WIDTH, width, Egl.HEIGHT, height, Egl.NONE];
        _eglSurface =
            Egl.CreatePbufferSurface(s_eglDisplay, s_eglConfig, pbufAttribs);
        if (_eglSurface == Egl.NO_SURFACE) {
          throw new InvalidOperationException(
              $"Egl.CreatePbufferSurface failed ({Egl.GetError()}).");
        }

        // CreateContext(display, config, shareContext, attribList):
        // Egl.NO_CONTEXT means do not share OpenGL objects with another
        // context, and [Egl.NONE] is an empty attribute list accepting Mesa's
        // default desktop OpenGL version and profile.
        _eglContext = Egl.CreateContext(s_eglDisplay, s_eglConfig,
                                        Egl.NO_CONTEXT, [Egl.NONE]);
        if (_eglContext == Egl.NO_CONTEXT) {
          throw new InvalidOperationException(
              $"Egl.CreateContext failed ({Egl.GetError()}).");
        }

        // MakeCurrent(display, drawSurface, readSurface, context): EGL lets a
        // context bind separate draw (render target) and read (pixel readback)
        // surfaces. Pass _eglSurface for both so drawing (GL.Clear, draw calls)
        // and readback (GL.ReadPixels) target the same pbuffer.
        if (!Egl.MakeCurrent(s_eglDisplay, _eglSurface, _eglSurface,
                             _eglContext)) {
          throw new InvalidOperationException(
              $"Egl.MakeCurrent failed ({Egl.GetError()}).");
        }

        if (!s_eglBindingsLoaded) {
          // OpenTK's GL.* methods dispatch through a static function-pointer
          // table that starts empty. Normally NativeWindow's constructor
          // populates it via InitializeGlBindings() using GLFWBindingsContext.
          // On Linux our NativeWindow shell uses ContextAPI.NoAPI (so it skips
          // InitializeGlBindings and GLFW has no GL context), so load the
          // pointers directly from Egl.GetProcAddress instead.
          GL.LoadBindings(new DelegateBindingsContext(Egl.GetProcAddress));
          s_eglBindingsLoaded = true;
        }
      }
    } catch (Exception ex) when (ex is EglException or DllNotFoundException or
                                     EntryPointNotFoundException) {
      throw new InvalidOperationException(
          "StoryTest could not initialize a headless OpenGL context on " +
              "Linux. Install Mesa EGL (libEGL.so.1) with GPU or llvmpipe " +
              $"support.\nEGL error: {ex.Message}",
          ex);
    }
  }

  /// <summary>
  /// Creates a <see cref="GameWindowNative"/> backed by GLFW's
  /// <see cref="Platform.Null"/> with <see cref="ContextAPI.NoAPI"/> so
  /// <see cref="ClientPlatformWindows.window"/> has a real window shell
  /// (<c>ClientSize</c>, <c>CursorState</c>, <c>Cursor</c>, and
  /// <c>IsFocused</c>) without loading OSMesa or touching Wayland/X11.
  /// </summary>
  private static GameWindowNative CreateNullPlatformWindow(int width,
                                                           int height) {
    lock (InitLock) {
      if (!s_nullGlfwInitialized) {
        // Test runners (such as MSTest) execute tests on worker threads rather
        // than managed thread 1; disable OpenTK's main-thread check so
        // Platform.Null windows can be created on the test thread.
        GLFWProvider.CheckForMainThread = false;
        GLFW.InitHint(InitHintPlatform.Platform, Platform.Null);
        if (!GLFW.Init()) {
          throw new InvalidOperationException(
              "GLFW.Init() failed on Platform.Null.");
        }
        GLFWProvider.EnsureInitialized();
        s_nullGlfwInitialized = true;
      }
    }

    // Bypass GameWindowNative..ctor (which calls Context.SwapBuffers() on a
    // null NoAPI Context) by initializing only the base NativeWindow.
    NativeWindowSettings settings =
        new() { Title = "StoryTest", ClientSize = new Vector2i(width, height),
                StartVisible = false, API = ContextAPI.NoAPI };
    GameWindowNative window =
        (GameWindowNative)RuntimeHelpers.GetUninitializedObject(
            typeof(GameWindowNative));
    window.InvokeBaseConstructor(settings);
    // Platform.Null windows never receive OS focus events; mark focused so
    // ClientMain allows MouseGrabbed and in-world interactions.
    window.MutableIsFocused = true;
    return window;
  }

  private static unsafe GameWindowNative InitHiddenWindow(int width,
                                                          int height) {
    try {
      lock (InitLock) {
        GLFWProvider.CheckForMainThread = false;
        GLFWProvider.EnsureInitialized();

        // Simulates ClientProgram.AttemptToOpenWindow's desktop OpenGL 3.3+
        // GameWindowNative without displaying a window on screen. We call
        // GLFW.CreateWindow directly rather than NativeWindow..ctor because
        // OpenTK 4's NativeWindow constructor unconditionally calls
        // GLFW.GetVideoMode(CurrentMonitor), which access-violates when GLFW
        // enumerates 0 monitors (for example, Windows SSH Session 0 or
        // headless CI). Setting explicit size limits overrides Win32's default
        // WM_GETMINMAXINFO ptMaxTrackSize so NativeWindow.ClientSize reports
        // the exact requested dimensions for SetupDefaultFrameBuffers().
        GLFW.DefaultWindowHints();
        GLFW.WindowHint(WindowHintBool.Visible, false);
        GLFW.WindowHint(WindowHintBool.Focused, false);
        GLFW.WindowHint(WindowHintBool.Decorated, false);
        GLFW.WindowHint(WindowHintBool.ScaleFramebuffer, false);
        GLFW.WindowHint(WindowHintClientApi.ClientApi, ClientApi.OpenGlApi);
        GLFW.WindowHint(WindowHintInt.ContextVersionMajor, 3);
        GLFW.WindowHint(WindowHintInt.ContextVersionMinor, 3);
        GLFW.WindowHint(WindowHintOpenGlProfile.OpenGlProfile,
                        OpenGlProfile.Core);
        if (OperatingSystem.IsMacOS()) {
          GLFW.WindowHint(WindowHintBool.OpenGLForwardCompat, true);
        }

        Window *windowPtr =
            GLFW.CreateWindow(width, height, "StoryTest", null, null);
        if (windowPtr == null) {
          OpenTK.Windowing.GraphicsLibraryFramework.ErrorCode code =
              GLFW.GetError(out string description);
          throw new InvalidOperationException(
              $"GLFW.CreateWindow failed ({code}: {description}).");
        }

        // SetWindowSizeLimits(window, minWidth, minHeight, maxWidth,
        // maxHeight): lock both min and max to the exact requested dimensions
        // so Win32's default WM_GETMINMAXINFO does not clamp the hidden window
        // smaller.
        GLFW.SetWindowSizeLimits(windowPtr, width, height, width, height);
        GLFW.SetWindowSize(windowPtr, width, height);
        GLFW.GetWindowSize(windowPtr, out int actualW, out int actualH);
        if (actualW != width || actualH != height) {
          GLFW.DestroyWindow(windowPtr);
          throw new InvalidOperationException(
              "Hidden GLFW window was clamped by the OS from " +
              $"{width}x{height} to {actualW}x{actualH}.");
        }

        GLFWGraphicsContext context = new(windowPtr);
        context.MakeCurrent();
        if (!s_glfwBindingsLoaded) {
          // Because InitHiddenWindow bypasses NativeWindow..ctor (to avoid its
          // null-monitor crash), OpenTK's automatic InitializeGlBindings() step
          // never ran. Populate OpenTK's GL.* function-pointer table directly.
          GL.LoadBindings(new GLFWBindingsContext());
          s_glfwBindingsLoaded = true;
        }

        GameWindowNative window =
            (GameWindowNative)RuntimeHelpers.GetUninitializedObject(
                typeof(GameWindowNative));
        window.InitializeFromGlfwWindow(windowPtr, context);
        return window;
      }
    } catch (Exception ex) when (ex is GLFWException or DllNotFoundException or
                                     EntryPointNotFoundException) {
      throw new InvalidOperationException(
          "StoryTest could not initialize a headless OpenGL context.\n" +
              $"GLFW error: {ex.Message}",
          ex);
    }
  }

  private class DelegateBindingsContext(Func<string, IntPtr> loader)
      : IBindingsContext {
    public IntPtr GetProcAddress(string procName) => loader(procName);
  }
}
