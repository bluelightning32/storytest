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
  /// <summary>
  /// Creates a <see cref="ModLoader"/> pointing
  /// <c>APP_CONTEXT_BASE_DIRECTORY</c> temporarily at <paramref name="vsPath"/>
  /// so <c>ModCompilationContext</c> resolves Vintage Story's DLLs from the
  /// game install directory. Adds <c>BaseDirectory/..</c> to mod search paths
  /// only when <c>modinfo.json</c> is present in <c>BaseDirectory</c>.
  /// </summary>
  /// <param name="api">Core API passed to <see cref="ModLoader"/>.</param>
  /// <param name="vsPath">Validated path to the Vintage Story installation
  /// directory.</param>
  /// <param name="traceLog">Whether to enable <see cref="ModLoader"/> trace
  /// logging.</param>
  /// <param name="logSkippedSearchPath">When <c>true</c> and
  /// <c>modinfo.json</c> is absent, logs a notification explaining why the test
  /// output directory was skipped from mod discovery.</param>
  /// <returns>The initialized <see cref="ModLoader"/>.</returns>
  internal static ModLoader CreateModLoader(ICoreAPI api, string vsPath,
                                            bool traceLog,
                                            bool logSkippedSearchPath) {
    // AppDomain.CurrentDomain.BaseDirectory points to something like
    // "source/test/bin/Debug/net10.0". When a mod test project copies its
    // modinfo.json into the output directory, adding its parent directory lets
    // ModLoader.LoadModInfos load the project as a mod. Skip adding the parent
    // directory when no modinfo.json is present (such as in StoryTest's own
    // self-tests) so ModLoader does not log a spurious missing-modinfo.json
    // error.
    bool hasModInfo = File.Exists(
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "modinfo.json"));
    string[] modSearchPaths =
        hasModInfo ? [Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")]
                   : [];
    if (!hasModInfo && logSkippedSearchPath) {
      api.Logger.Notification(
          "No modinfo.json found in {0}; skipping test output directory from " +
              "mod discovery.",
          AppDomain.CurrentDomain.BaseDirectory);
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
  /// the test output directory—and removes <see cref="ModSystem"/>s rejected
  /// by <paramref name="isAllowed"/>.
  /// </summary>
  internal static void LoadAndFilterMods(ModLoader loader, EnumAppSide side,
                                         ILogger logger, string vsPath,
                                         bool loadCreativeMod,
                                         System.Func<Type, bool> isAllowed) {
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
      ModInfo modInfo =
          modContainer.LoadModInfoFromModInfoAttribute(info, [], out _);
      modContainer.SetInfo(modInfo);
      mods.Add(modContainer);
    }

    // Add the project's mod to the list, stripping any built-in VS mod DLLs
    // copied into the test output directory.
    List<ModContainer> discoveredMods = loader.LoadModInfos();
    foreach (ModContainer mod in discoveredMods) {
      mod.Unpack(loader.UnpackPath);
      mod.AssemblyFiles.RemoveAll(AssemblyHasModInfoAttribute);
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

  private static bool AssemblyHasModInfoAttribute(string path) {
    using AssemblyDefinition assemblyDefinition =
        AssemblyDefinition.ReadAssembly(path);
    foreach (CustomAttribute attribute in assemblyDefinition.CustomAttributes) {
      if (attribute.AttributeType.FullName ==
          typeof(ModInfoAttribute).FullName) {
        return true;
      }
    }
    return false;
  }
}
