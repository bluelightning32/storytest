using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

using OpenTK;

using Vintagestory;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class ClientPlatformWindowsExtensions {
  private static readonly FieldInfo LoggerField = GetNonPublicField("logger");
  private static readonly FieldInfo FrameBuffersField =
      GetNonPublicField("frameBuffers");
  private static readonly FieldInfo UptimeStopwatchField =
      GetNonPublicField("uptimeStopWatch");
  private static readonly FieldInfo ScreenQuadField =
      GetNonPublicField("screenQuad");
  private static readonly MethodInfo SetCurrentMouseCursorMethod =
      typeof(ClientPlatformWindows)
          .GetProperty("CurrentMouseCursor")
          ?.GetSetMethod(nonPublic: true) ??
      throw new MissingMemberException(typeof(ClientPlatformWindows).FullName,
                                       "CurrentMouseCursor");

  private static FieldInfo GetNonPublicField(string fieldName) {
    return typeof(ClientPlatformWindows)
               .GetField(fieldName,
                         BindingFlags.Instance | BindingFlags.NonPublic) ??
           throw new MissingFieldException(
               typeof(ClientPlatformWindows).FullName, fieldName);
  }

  extension(ClientPlatformWindows platform) {
    /// <summary>
    /// Gets the internal <see cref="Stopwatch"/> backing
    /// <see cref="ClientPlatformWindows.EllapsedMs"/> so tests can advance
    /// elapsed client time deterministically via
    /// <see cref="StopwatchExtensions.AdvanceMilliseconds"/>.
    /// </summary>
    public Stopwatch UptimeStopwatch =>
        (Stopwatch)UptimeStopwatchField.GetValue(platform);

    /// <summary>
    /// Gets the internal full-screen quad <see cref="MeshRef"/> allocated by
    /// <c>ClientPlatformWindows.SetupDefaultFrameBuffers()</c> so
    /// <see cref="TestClient.Dispose"/> can free it cleanly.
    /// </summary>
    public MeshRef ScreenQuad => (MeshRef)ScreenQuadField.GetValue(platform);

    /// <summary>
    /// Sets <see cref="ClientPlatformWindows"/>'s private <c>logger</c> field
    /// (named <c>MutableLogger</c> because
    /// <see cref="ClientPlatformWindows.Logger"/> is read-only).
    /// </summary>
    public Logger MutableLogger {
      // Use the already existing ClientPlatformWindows.Logger getter.
      set => LoggerField.SetValue(platform, value);
    }

    /// <summary>
    /// Sets <see cref="ClientPlatformWindows"/>'s private <c>frameBuffers</c>
    /// field (named <c>MutableFrameBuffers</c> because
    /// <see cref="ClientPlatformWindows.FrameBuffers"/> is read-only).
    /// </summary>
    public List<FrameBufferRef> MutableFrameBuffers {
      // Use the already existing ClientPlatformWindows.FrameBuffers getter.
      set => FrameBuffersField.SetValue(platform, value);
    }

    /// <summary>
    /// Sets <see cref="ClientPlatformWindows.CurrentMouseCursor"/> via its
    /// <c>protected</c> setter (named <c>MutableCurrentMouseCursor</c> because
    /// the setter is inaccessible across sibling instances).
    /// </summary>
    public string MutableCurrentMouseCursor {
      // Use the already existing ClientPlatformWindows.CurrentMouseCursor
      // getter.
      set => SetCurrentMouseCursorMethod.Invoke(platform, [value]);
    }

    /// <summary>
    /// <para>Configures a real <see cref="ClientPlatformWindows"/> created with
    /// <c>logger: null</c> for headless execution.</para>
    ///
    /// <para>Passing <c>logger: null</c> makes
    /// <see cref="ClientPlatformWindows"/>'s constructor skip
    /// <c>XPlatformInterfaces.GetInterface()</c> and
    /// <c>XPlatInterface.GetScreenSize()</c> (which probe X11/Wayland on Linux
    /// and fail without a display server) and install a temporary
    /// <c>NullLogger</c>. This method then injects the real
    /// <paramref name="logger"/> and virtual <paramref name="windowSize"/>
    /// directly.</para>
    /// </summary>
    /// <param name="logger">Logger to attach to the platform.</param>
    /// <param name="windowSize">Virtual window and screen dimensions.</param>
    /// <param name="window">Headless <see cref="GameWindowNative"/> owned by
    /// <see cref="HeadlessGlContext"/>.</param>
    public void ConfigureForHeadless(Logger logger, Size2i windowSize,
                                     GameWindowNative window) {
      ArgumentNullException.ThrowIfNull(logger);
      ArgumentNullException.ThrowIfNull(windowSize);
      ArgumentNullException.ThrowIfNull(window);

      platform.MutableLogger = logger;
      platform.WindowSize.Width = windowSize.Width;
      platform.WindowSize.Height = windowSize.Height;
      platform.FramebufferSize.Width = windowSize.Width;
      platform.FramebufferSize.Height = windowSize.Height;
      platform.ScreenSize.Width = windowSize.Width;
      platform.ScreenSize.Height = windowSize.Height;
      // Initialize frameBuffers to an empty list before
      // SetupDefaultFrameBuffers.
      platform.MutableFrameBuffers = [];
      platform.window = window;
      // Route EnumFrameBuffer.Primary directly to framebuffer 0.
      platform.ToggleOffscreenBuffer(false);
      // Reset uptimeStopWatch so EllapsedMs advances only via
      // AdvanceMilliseconds.
      platform.UptimeStopwatch.Reset();
      platform.MouseGrabbed = true;
    }
  }

  /// <summary>
  /// Creates an uninitialized <see cref="ClientPlatformWindows"/> marked
  /// <see cref="ClientPlatformAbstract.IsShuttingDown"/> = <c>true</c> for
  /// <c>ScreenManager.Platform</c> after <see cref="TestClient"/> disposal,
  /// preventing Vintage Story's <c>VAO</c> (OpenGL Vertex Array Object
  /// <see cref="MeshRef"/> wrapper) leak-detector finalizer <c>~VAO()</c> from
  /// crashing on a null <c>ScreenManager.Platform</c> while holding zero
  /// window, OpenGL, or asset references.
  /// </summary>
  internal static ClientPlatformWindows CreateShuttingDownSentinel() {
    ClientPlatformWindows sentinel =
        (ClientPlatformWindows)RuntimeHelpers.GetUninitializedObject(
            typeof(ClientPlatformWindows));
    sentinel.IsShuttingDown = true;
    return sentinel;
  }
}
