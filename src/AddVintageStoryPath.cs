using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

using Vintagestory.Common.Convert;

namespace Delightful.StoryTest;

// This class allows the Vintagestory dlls to be loaded from $(VINTAGE_STORY).
internal static class AddVintageStoryPath {
  static ResolveEventHandler s_assemblyResolveDelegate = null;

#pragma warning disable CA2255
  [ModuleInitializer]
  internal static void ModuleInitialize() {
    foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies()) {
      TryRegisterNativeResolver(assembly);
    }
    // Add a static variable for the custom resolver so that one can check in
    // the debugger whether this module initializer has run yet.
    s_assemblyResolveDelegate = LoadFromVintageStory;
    // Whenever a managed assembly cannot be found in the normal probe path, try
    // looking in $(VINTAGE_STORY).
    AppDomain.CurrentDomain.AssemblyResolve += s_assemblyResolveDelegate;
    // For any loaded assembly, see if it needs a custom unmanaged library
    // search path.
    AppDomain.CurrentDomain.AssemblyLoad +=
        (object sender, AssemblyLoadEventArgs args) =>
            TryRegisterNativeResolver(args.LoadedAssembly);
  }
#pragma warning restore CA2255

  /// <summary>
  /// Reads and validates the <c>VINTAGE_STORY</c> environment variable without
  /// throwing.
  /// </summary>
  /// <param name="vsPath">Validated path to the Vintage Story installation
  /// directory when the method returns <c>true</c>; otherwise
  /// <c>null</c>.</param>
  /// <param name="errorMessage">Actionable error description when the method
  /// returns <c>false</c>; otherwise <c>null</c>.</param>
  /// <returns><c>true</c> if <c>VINTAGE_STORY</c> points to a valid Vintage
  /// Story installation directory; otherwise <c>false</c>.</returns>
  internal static bool
  TryGetValidatedVintageStoryPath(out string vsPath, out string errorMessage) {
    vsPath = Environment.GetEnvironmentVariable("VINTAGE_STORY");
    if (string.IsNullOrWhiteSpace(vsPath)) {
      vsPath = null;
      errorMessage =
          "The VINTAGE_STORY environment variable is not set. Set " +
          "VINTAGE_STORY to your Vintage Story installation directory (the " +
          "folder containing VintagestoryAPI.dll and assets/).";
      return false;
    }
    if (!Directory.Exists(vsPath) ||
        !File.Exists(Path.Combine(vsPath, "VintagestoryAPI.dll")) ||
        !Directory.Exists(Path.Combine(vsPath, "assets"))) {
      errorMessage =
          $"The VINTAGE_STORY environment variable points to '{vsPath}', " +
          "which does not look like a Vintage Story installation directory " +
          "(expected VintagestoryAPI.dll and an assets/ folder).";
      vsPath = null;
      return false;
    }
    errorMessage = null;
    return true;
  }

  /// <summary>
  /// Reads and validates the <c>VINTAGE_STORY</c> environment variable,
  /// throwing a descriptive <see cref="InvalidOperationException"/> if it is
  /// unset or does not point to a Vintage Story installation directory.
  /// </summary>
  internal static string GetValidatedVintageStoryPath() {
    if (!TryGetValidatedVintageStoryPath(out string vsPath,
                                         out string errorMessage)) {
      throw new InvalidOperationException(errorMessage);
    }
    return vsPath;
  }

  /// <summary>
  /// Finds an assembly inside the Vintage Story directory
  /// </summary>
  /// <param name="vsDir">Vintage Story directory</param>
  /// <param name="name">assembly to search for</param>
  /// <returns>absolute path to the assembly inside vsDir, or null if it does
  /// not contain the assembly.</returns>
  private static string FindVintageStoryAssembly(string vsDir,
                                                 AssemblyName name) {
    if (vsDir == null) {
      return null;
    }
    string dllName = name.Name + ".dll";
    string assemblyFile = Path.Combine(vsDir, dllName);
    if (File.Exists(assemblyFile)) {
      return assemblyFile;
    }
    foreach (string subdir in new string[] { "Lib", "Mods" }) {
      assemblyFile = Path.Combine(vsDir, subdir, dllName);
      if (File.Exists(assemblyFile)) {
        return assemblyFile;
      }
    }
    return null;
  }

  /// <summary>
  /// Try to load an assembly from inside the $(VINTAGE_STORY) directory
  /// </summary>
  /// <param name="sender">unused</param>
  /// <param name="args">the assembly to load</param>
  /// <returns>the loaded assembly, or null if it was not found in
  /// $(VINTAGE_STORY)</returns>
  static Assembly LoadFromVintageStory(object sender, ResolveEventArgs args) {
    // AssemblyResolve fires process-wide, including for unrelated assemblies
    // such as satellite .resources DLLs, so report the validation error to
    // stderr and return null instead of throwing.
    if (!TryGetValidatedVintageStoryPath(out string vsDir,
                                         out string errorMessage)) {
      Console.Error.WriteLine($"StoryTest error: {errorMessage}");
      return null;
    }
    string file = FindVintageStoryAssembly(vsDir, new AssemblyName(args.Name));
    if (file == null)
      return null;
    return Assembly.LoadFrom(file);
  }

  /// <summary>
  /// Register a custom unmanaged library resolver on the assembly, if the
  /// assembly mirrors one in the $(VINTAGE_STORY) directory. If the assembly
  /// tries to load any unmanaged libraries, the custom resolver will search the
  /// $(VINTAGE_STORY) directory.
  /// </summary>
  /// <param name="assembly"></param>
  static void TryRegisterNativeResolver(Assembly assembly) {
    if (assembly.IsDynamic)
      return;
    if (!TryGetValidatedVintageStoryPath(out string vsDir, out _)) {
      return;
    }
    if (assembly.Location.Contains(vsDir)) {
      // This was already loaded from VS. It does not need a custom unmanaged
      // search path.
      return;
    }

    string found = FindVintageStoryAssembly(vsDir, assembly.GetName());
    if (found != null) {
      if (assembly.GetName().Name == "VintagestoryLib") {
        // VintagestoryLib installs its own native resolver in the ZstdNative
        // static initializer. Trying to install a different native resolver
        // here will cause the ZstdNative static initializer to fail later.
        LoadZstdNative(vsDir);
        return;
      }
      if (assembly.GetName().Name ==
          "OpenTK.Windowing.GraphicsLibraryFramework") {
        // GLFWNative installs its own DllImportResolver in its static
        // constructor. Pre-load Vintage Story's bundled GLFW library so it
        // resolves to the game's GLFW 3.4 build (with Platform.Null support)
        // without colliding with GLFWNative's resolver.
        PreloadBundledGlfw(vsDir);
        return;
      }
      AssemblyDependencyResolver resolver = new(found);
      try {
        NativeLibrary.SetDllImportResolver(assembly, (libraryName, _, _) => {
          string foundUnmanaged =
              resolver.ResolveUnmanagedDllToPath(libraryName);
          if (foundUnmanaged != null) {
            return NativeLibrary.Load(foundUnmanaged);
          }
          // Vintage Story's bundled cairo-sharp assembly imports the
          // Windows-style library name "libcairo-2", and the game does not
          // bundle native Cairo on Linux or macOS. When
          // AssemblyDependencyResolver does not find it in $(VINTAGE_STORY),
          // map it to the system-installed libcairo.so.2 / libcairo.2.dylib
          // SONAME and load it via the OS default library search path.
          string alias = GetNativeLibraryAlias(libraryName);
          if (alias != null && NativeLibrary.TryLoad(alias, assembly, null,
                                                     out IntPtr aliasHandle)) {
            return aliasHandle;
          }
          return IntPtr.Zero;
        });
      } catch (InvalidOperationException) {
        // Ignore the exception if a resolver is already set on the assembly.
        // There is no cleaner way to check if a resolver is already set
        // beforehand.
      }
    }
  }

  private static string GetNativeLibraryAlias(string libraryName) {
    if (libraryName is not("libcairo-2" or "libcairo-2.dll")) {
      return null;
    }
    if (OperatingSystem.IsLinux()) {
      return "libcairo.so.2";
    }
    if (OperatingSystem.IsMacOS()) {
      return "libcairo.2.dylib";
    }
    return null;
  }

  private static void PreloadBundledGlfw(string vsDir) {
    string fileName = OperatingSystem.IsWindows() ? "glfw3.dll"
                      : OperatingSystem.IsMacOS() ? "libglfw.3.dylib"
                                                  : "libglfw.so.3";
    string path = Path.Combine(vsDir, "Lib", fileName);
    if (File.Exists(path)) {
      // Loading the full path inside $(VINTAGE_STORY)/Lib/ and leaving it
      // resident (never calling NativeLibrary.Free) means that when
      // GLFWNative's own DllImportResolver later requests GLFW by bare filename
      // ("glfw3.dll", "libglfw.so.3", or "libglfw.3.dylib"), the OS dynamic
      // loader (LoadLibrary on Windows, or dlopen matching libglfw.so.3's
      // DT_SONAME on Linux) returns this already-loaded bundled module instead
      // of searching system paths (which may fail or pick an older system GLFW
      // without Platform.Null support).
      _ = NativeLibrary.TryLoad(path, out _);
    }
  }

  static private void LoadZstdNative(string vsDir) {
    // On Linux, the VS resolver will attempt to load libzstd.so from the system
    // path first. On Windows (or if libzstd cannot be found on Linux), it will
    // try to load it relative to AppDomain.CurrentDomain.BaseDirectory,
    // expecting that to be the VS installation directory.
    // AppDomain.CurrentDomain.BaseDirectory can be set with
    // `AppDomain.CurrentDomain.SetData` or `AppContext.SetData`.
    // `AppContext.SetData` is preferred because it was introduced later.
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", vsDir);

    // This triggers loading zstd.
    Version _ = ZstdNative.Version;

    // Reset the AppDomain.CurrentDomain.BaseDirectory.
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", null);
  }
}
