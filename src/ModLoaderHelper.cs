using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using Delightful.StoryTest.Extensions;

using Mono.Cecil;

using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.Common;
using Vintagestory.GameContent;

namespace Delightful.StoryTest;

/// <summary>
/// Shared mod-discovery, built-in mod loading, and asset-origin filtering
/// helpers extracted from <see cref="FakeServerSystemModHandler"/> for
/// reuse across server and client mod handlers.
/// </summary>
internal static class ModLoaderHelper {
  // Mod IDs of all three built-in Vintage Story mods (VSEssentials,
  // VSSurvivalMod, VSCreativeMod). Always includes "creative" even when
  // loadCreativeMod is false, because MSBuild may still copy VSCreativeMod.dll
  // into the test output folder alongside the mod under test and it must still
  // be stripped from the project mod's AssemblyFiles.
  private static readonly HashSet<string> BuiltInModIds =
      new(StringComparer.OrdinalIgnoreCase) { "game", "survival", "creative" };

  private static readonly StringComparison PathComparison =
      OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase
                                  : StringComparison.Ordinal;

  /// <summary>
  /// Creates a <see cref="ModLoader"/> pointing
  /// <c>APP_CONTEXT_BASE_DIRECTORY</c> temporarily at <paramref name="vsPath"/>
  /// so <c>ModCompilationContext</c> resolves Vintage Story's DLLs from the
  /// game install directory. Adds <paramref name="testOutputDir"/>'s parent to
  /// mod search paths only when <c>modinfo.json</c> is present in
  /// <paramref name="testOutputDir"/>.
  /// </summary>
  /// <param name="api">Core API passed to <see cref="ModLoader"/>.</param>
  /// <param name="vsPath">Validated path to the Vintage Story installation
  /// directory.</param>
  /// <param name="testOutputDir">Test output directory (typically
  /// <c>AppDomain.CurrentDomain.BaseDirectory</c> before
  /// <c>APP_CONTEXT_BASE_DIRECTORY</c> is redirected).</param>
  /// <param name="traceLog">Whether to enable <see cref="ModLoader"/> trace
  /// logging.</param>
  /// <param name="logSkippedSearchPath">When <c>true</c> and
  /// <c>modinfo.json</c> is absent, logs a notification explaining why the test
  /// output directory was skipped from mod discovery.</param>
  /// <returns>The initialized <see cref="ModLoader"/>.</returns>
  internal static ModLoader CreateModLoader(ICoreAPI api, string vsPath,
                                            string testOutputDir, bool traceLog,
                                            bool logSkippedSearchPath) {
    // testOutputDir points to something like "source/test/bin/Debug/net10.0".
    // When a mod test project copies its modinfo.json into the output
    // directory, adding its parent directory lets ModLoader.LoadModInfos load
    // the project as a mod. Skip adding the parent directory when no
    // modinfo.json is present (such as in StoryTest's own self-tests) so
    // ModLoader does not log a spurious missing-modinfo.json error.
    bool hasModInfo = File.Exists(Path.Combine(testOutputDir, "modinfo.json"));
    string[] modSearchPaths =
        hasModInfo ? [Path.Combine(testOutputDir, "..")] : [];
    if (!hasModInfo && logSkippedSearchPath) {
      api.Logger.Notification(
          "No modinfo.json found in {0}; skipping test output directory from " +
              "mod discovery.",
          testOutputDir);
    }

    // The ModLoader constructor calls ModCompilationContext, which loads VS
    // DLLs from GamePaths.Binaries (rooted at APP_CONTEXT_BASE_DIRECTORY).
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", vsPath);
    ModLoader loader = new(api, modSearchPaths, traceLog);
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", null);
    return loader;
  }

  /// <summary>
  /// Loads built-in Vintage Story mods (including optional
  /// <c>VSCreativeMod</c>) plus any project mod discovered by
  /// <paramref name="loader"/>—stripping duplicate built-in DLLs copied into
  /// <paramref name="testOutputDir"/>—and removes <see cref="ModSystem"/>s
  /// rejected by <paramref name="isAllowed"/>.
  /// </summary>
  /// <param name="loader">The <see cref="ModLoader"/> created by
  /// <see cref="CreateModLoader"/>.</param>
  /// <param name="side">Application side being initialized.</param>
  /// <param name="logger">Logger passed to built-in mod containers.</param>
  /// <param name="vsPath">Validated path to the Vintage Story installation
  /// directory.</param>
  /// <param name="testOutputDir">Test output directory (typically
  /// <c>AppDomain.CurrentDomain.BaseDirectory</c> before
  /// <c>APP_CONTEXT_BASE_DIRECTORY</c> is redirected).</param>
  /// <param name="loadCreativeMod">Whether to load <c>VSCreativeMod.dll</c>
  /// alongside <c>VSEssentials</c> and <c>VSSurvivalMod</c>.</param>
  /// <param name="isAllowed">Predicate determining which instantiated
  /// <see cref="ModSystem"/> types remain enabled.</param>
  internal static void LoadAndFilterMods(ModLoader loader, EnumAppSide side,
                                         ILogger logger, string vsPath,
                                         string testOutputDir,
                                         bool loadCreativeMod,
                                         System.Func<Type, bool> isAllowed) {
    List<ModContainer> mods = LoadBuiltInMods(logger, vsPath, loadCreativeMod);

    // Add discovered mods to the list. Only unpack and strip built-in VS mod
    // DLLs for the auto-discovered test output directory itself so external
    // code mods keep their own [assembly: ModInfo(...)] DLLs and are unpacked
    // natively by loader.LoadMods(side, mods).
    string normalizedTestOutputDir = NormalizePath(testOutputDir);
    List<ModContainer> discoveredMods = loader.LoadModInfos();
    foreach (ModContainer mod in discoveredMods) {
      if (mod.SourceType == EnumModSourceType.Folder &&
          mod.FolderPath != null &&
          string.Equals(NormalizePath(mod.FolderPath), normalizedTestOutputDir,
                        PathComparison)) {
        // Folder mods are already unzipped on disk; calling Unpack on an
        // EnumModSourceType.Folder mod skips zip extraction and only scans
        // FolderPath to populate mod.AssemblyFiles and mod.SourceFiles.
        // Calling it early lets us strip duplicate built-in VS DLLs now; when
        // loader.LoadMods calls Unpack later, it sees AssemblyFiles is already
        // non-empty and returns immediately without re-adding them.
        mod.Unpack(loader.UnpackPath);
        mod.AssemblyFiles.RemoveAll(IsBuiltInModAssembly);
      }
    }
    mods.AddRange(discoveredMods);

    loader.LoadMods(side, mods);

    loader.EnabledSystems.RemoveAll(system => !isAllowed(system.GetType()));
  }

  /// <summary>
  /// Wraps vanilla <see cref="AssetManager.CustomModOrigins"/> in
  /// <see cref="FilterOrigin"/> using <paramref name="allowLists"/>, adds
  /// <paramref name="extraPaths"/> as unfiltered
  /// <see cref="FolderOrigin"/>s, loads external assets, and optionally reloads
  /// <see cref="Lang"/> translations for <paramref name="languageCode"/>.
  /// </summary>
  internal static void WrapOriginsAndLoadAssets(
      AssetManager assetManager, ModLoader loader, ILogger logger,
      Dictionary<AssetCategory, HashSet<string>> allowLists,
      IEnumerable<string> extraPaths, bool loadLang, string languageCode) {
    for (int i = 0; i < assetManager.CustomModOrigins.Count; i++) {
      assetManager.CustomModOrigins[i] =
          new FilterOrigin(assetManager.CustomModOrigins[i], allowLists);
    }
    foreach (string path in extraPaths) {
      assetManager.CustomAppOrigins.Add(new FolderOrigin(path));
    }
    assetManager.AddExternalAssets(logger, loader);

    if (loadLang) {
      foreach (KeyValuePair<string, ITranslationService> language in Lang
                   .AvailableLanguages) {
        language.Value.Invalidate();
      }
      Lang.Load(logger, assetManager, languageCode);
    }
  }

  private static List<ModContainer>
  LoadBuiltInMods(ILogger logger, string vsPath, bool loadCreativeMod) {
    // Unlike BuiltInModIds (which always lists all three built-in mod IDs to
    // strip from the test output folder), builtinAssemblies holds only the
    // built-in assemblies actually being loaded for this test run (omitting
    // VSCreativeMod unless loadCreativeMod is true).
    List<Assembly> builtinAssemblies = [
      typeof(Vintagestory.ServerMods.Core).Assembly,
      typeof(SurvivalCoreSystem).Assembly
    ];
    if (loadCreativeMod) {
      string creativeDll = Path.Combine(vsPath, "Mods", "VSCreativeMod.dll");
      builtinAssemblies.Add(Assembly.LoadFrom(creativeDll));
    }

    List<ModContainer> mods = [];
    foreach (Assembly modAssembly in builtinAssemblies) {
      ModInfoAttribute info =
          modAssembly.GetCustomAttribute<ModInfoAttribute>();
      ModContainer modContainer = ModContainer.CreateIfSourceTypeIsUnderstood(
          new FileInfo(modAssembly.Location), logger, true);
      ModInfo modInfo = modContainer.LoadModInfoFromModInfoAttribute(
          info, [], out ModWorldConfiguration worldConfig);
      modContainer.SetInfo(modInfo);
      modContainer.SetWorldConfig(worldConfig);
      mods.Add(modContainer);
    }
    return mods;
  }

  private static string NormalizePath(string path) {
    return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
  }

  /// <summary>
  /// Inspects the assembly at <paramref name="path"/> with Mono.Cecil (without
  /// loading it into the runtime) and reports whether its
  /// <see cref="ModInfoAttribute"/> declares one of Vintage Story's built-in
  /// mod IDs (<see cref="BuiltInModIds"/>).
  /// </summary>
  /// <param name="path">Path to a <c>.dll</c> file discovered in the test
  /// output directory.</param>
  /// <returns><c>true</c> if the assembly is a built-in Vintage Story mod;
  /// <c>false</c> otherwise (including for native, non-managed DLLs).</returns>
  private static bool IsBuiltInModAssembly(string path) {
    try {
      using AssemblyDefinition assemblyDefinition =
          AssemblyDefinition.ReadAssembly(path);
      foreach (CustomAttribute attribute in assemblyDefinition
                   .CustomAttributes) {
        if (attribute.AttributeType.FullName ==
                typeof(ModInfoAttribute).FullName &&
            attribute.ConstructorArguments.Count >= 2 &&
            attribute.ConstructorArguments[1].Value is string modId &&
            BuiltInModIds.Contains(modId)) {
          return true;
        }
      }
    } catch (BadImageFormatException) {
      return false;
    }
    return false;
  }
}
