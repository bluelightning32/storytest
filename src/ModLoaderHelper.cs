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

  private static readonly HashSet<string> SupportedModFileExtensions =
      new(StringComparer.OrdinalIgnoreCase) { ".zip", ".dll", ".cs" };

  private static readonly StringComparison PathComparison =
      OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase
                                  : StringComparison.Ordinal;

  internal readonly record struct ParsedAdditionalModPaths(
      List<string> SearchPaths, List<FileSystemInfo> DirectModEntries);

  internal readonly record struct ModLoadOptions(
      string VsPath, string TestOutputDir, bool LoadCreativeMod, bool TraceLog,
      ParsedAdditionalModPaths AdditionalPaths);

  /// <summary>
  /// Validates and classifies <paramref name="additionalModPaths"/> into
  /// mod-search directories (folders without <c>modinfo.json</c>) and direct
  /// mod entries (individual <c>.zip</c>/<c>.dll</c>/<c>.cs</c> files or mod
  /// folders containing <c>modinfo.json</c>).
  /// </summary>
  /// <param name="additionalModPaths">Caller-supplied external mod paths, or
  /// <c>null</c> for none.</param>
  /// <returns>The validated search directories and direct mod
  /// entries.</returns>
  internal static ParsedAdditionalModPaths
  ParseAdditionalModPaths(IEnumerable<string> additionalModPaths) {
    additionalModPaths ??= [];
    List<string> searchPaths = [];
    List<FileSystemInfo> directModEntries = [];
    foreach (string rawPath in additionalModPaths) {
      ClassifyAdditionalModPath(rawPath, searchPaths, directModEntries,
                                nameof(additionalModPaths));
    }
    return new ParsedAdditionalModPaths(searchPaths, directModEntries);
  }

  /// <summary>
  /// Creates a <see cref="ModLoader"/> pointing
  /// <c>APP_CONTEXT_BASE_DIRECTORY</c> temporarily at
  /// <see cref="ModLoadOptions.VsPath"/> so <c>ModCompilationContext</c>
  /// resolves Vintage Story's DLLs from the game install directory. Adds
  /// <see cref="ModLoadOptions.TestOutputDir"/>'s parent to mod search paths
  /// only when <c>modinfo.json</c> is present in
  /// <see cref="ModLoadOptions.TestOutputDir"/>, plus any search directories
  /// from <see cref="ModLoadOptions.AdditionalPaths"/>.
  /// </summary>
  /// <param name="api">Core API passed to <see cref="ModLoader"/>.</param>
  /// <param name="options">Mod-loading configuration for this server or client
  /// instance.</param>
  /// <param name="logSkippedSearchPath">When <c>true</c> and
  /// <c>modinfo.json</c> is absent, logs a notification explaining why the test
  /// output directory was skipped from mod discovery.</param>
  /// <returns>The initialized <see cref="ModLoader"/>.</returns>
  internal static ModLoader CreateModLoader(ICoreAPI api,
                                            ModLoadOptions options,
                                            bool logSkippedSearchPath) {
    // options.TestOutputDir points to something like
    // "source/test/bin/Debug/net10.0". When a mod test project copies its
    // modinfo.json into the output directory, adding its parent directory lets
    // ModLoader.LoadModInfos load the project as a mod. Skip adding the parent
    // directory when no modinfo.json is present (such as in StoryTest's own
    // self-tests) so ModLoader does not log a spurious missing-modinfo.json
    // error.
    bool hasModInfo =
        File.Exists(Path.Combine(options.TestOutputDir, "modinfo.json"));
    List<string> modSearchPaths = [];
    if (hasModInfo) {
      modSearchPaths.Add(Path.Combine(options.TestOutputDir, ".."));
    } else if (logSkippedSearchPath) {
      api.Logger.Notification(
          "No modinfo.json found in {0}; skipping test output directory from " +
              "mod discovery.",
          options.TestOutputDir);
    }
    modSearchPaths.AddRange(options.AdditionalPaths.SearchPaths);

    // The ModLoader constructor calls ModCompilationContext, which loads VS
    // DLLs from GamePaths.Binaries (rooted at APP_CONTEXT_BASE_DIRECTORY).
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", options.VsPath);
    ModLoader loader = new(api, modSearchPaths, options.TraceLog);
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", null);
    return loader;
  }

  /// <summary>
  /// Loads built-in Vintage Story mods (including optional
  /// <c>VSCreativeMod</c>), mods discovered from search paths (stripping only
  /// built-in VS mod DLLs copied into
  /// <see cref="ModLoadOptions.TestOutputDir"/>), and direct entries from
  /// <see cref="ModLoadOptions.AdditionalPaths"/>, then removes
  /// <see cref="ModSystem"/>s rejected by <paramref name="isAllowed"/>.
  /// </summary>
  /// <param name="loader">The <see cref="ModLoader"/> created by
  /// <see cref="CreateModLoader"/>.</param>
  /// <param name="api">Core server or client API supplying the target app side
  /// and logger.</param>
  /// <param name="options">Mod-loading configuration for this server or client
  /// instance.</param>
  /// <param name="isAllowed">Predicate determining which instantiated
  /// <see cref="ModSystem"/> types remain enabled.</param>
  internal static void LoadAndFilterMods(ModLoader loader, ICoreAPI api,
                                         ModLoadOptions options,
                                         System.Func<Type, bool> isAllowed) {
    List<ModContainer> mods =
        LoadBuiltInMods(api.Logger, options.VsPath, options.LoadCreativeMod);

    // Add mods discovered from search paths. Only unpack and strip built-in
    // VS mod DLLs for the auto-discovered test output directory itself so
    // external code mods keep their own [assembly: ModInfo(...)] DLLs and are
    // unpacked natively by loader.LoadMods(side, mods).
    string normalizedTestOutputDir = NormalizePath(options.TestOutputDir);
    List<ModContainer> discoveredMods = loader.LoadModInfos();
    HashSet<string> seenSourcePaths =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase
                                        : StringComparer.Ordinal);
    foreach (ModContainer mod in discoveredMods) {
      if (mod.SourcePath != null) {
        seenSourcePaths.Add(NormalizePath(mod.SourcePath));
      }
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

    List<ModContainer> directMods =
        CollectDirectMods(options.AdditionalPaths.DirectModEntries,
                          seenSourcePaths, api.Logger, options.TraceLog);
    if (directMods.Count > 0) {
      using ModAssemblyLoader assemblyLoader =
          new(loader.ModSearchPaths, [..mods, ..directMods]);
      foreach (ModContainer directMod in directMods) {
        directMod.LoadModInfo(assemblyLoader);
      }
      mods.AddRange(directMods);
    }

    loader.LoadMods(api.Side, mods);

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

  /// <summary>
  /// Validates <paramref name="rawPath"/> and appends it to either
  /// <paramref name="searchPaths"/> (for plain directories) or
  /// <paramref name="directModEntries"/> (for mod folders and single mod
  /// files).
  /// </summary>
  /// <param name="rawPath">Input mod file or directory path to validate and
  /// classify.</param>
  /// <param name="searchPaths">Output list receiving directories without
  /// <c>modinfo.json</c> for <see cref="ModLoader"/> search paths.</param>
  /// <param name="directModEntries">Output list receiving individual mod files
  /// and directories containing <c>modinfo.json</c>.</param>
  /// <param name="paramName">Input parameter name used in thrown
  /// <see cref="ArgumentException"/>s.</param>
  private static void
  ClassifyAdditionalModPath(string rawPath, List<string> searchPaths,
                            List<FileSystemInfo> directModEntries,
                            string paramName) {
    if (string.IsNullOrWhiteSpace(rawPath)) {
      throw new ArgumentException(
          "Additional mod path cannot be null or whitespace.", paramName);
    }

    string fullPath = Path.GetFullPath(rawPath);
    if (Directory.Exists(fullPath)) {
      // ModContainer.Unpack slices relative paths with
      // path.Substring(FolderPath.Length + 1), so strip any trailing slash.
      string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
      DirectoryInfo dirInfo = new(trimmed);
      if (ModContainer.GetSourceType(dirInfo) == EnumModSourceType.Folder) {
        directModEntries.Add(dirInfo);
      } else {
        searchPaths.Add(trimmed);
      }
    } else if (File.Exists(fullPath)) {
      // Check extensions explicitly rather than relying on
      // ModContainer.GetSourceType, because Enum.TryParse<EnumModSourceType>
      // accepts ".folder" and numeric strings such as ".0".
      string ext = Path.GetExtension(fullPath);
      if (!SupportedModFileExtensions.Contains(ext)) {
        throw new ArgumentException(
            $"Unsupported mod file extension '{ext}' for '{rawPath}'. " +
                "Expected .zip, .dll, .cs, or a directory.",
            paramName);
      }
      directModEntries.Add(new FileInfo(fullPath));
    } else {
      throw new FileNotFoundException(
          $"Additional mod path not found: '{rawPath}'.", rawPath);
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

  private static List<ModContainer>
  CollectDirectMods(List<FileSystemInfo> directModEntries,
                    HashSet<string> seenSourcePaths, ILogger logger,
                    bool traceLog) {
    List<ModContainer> directMods = [];
    foreach (FileSystemInfo entry in directModEntries) {
      string normalized = NormalizePath(entry.FullName);
      if (!seenSourcePaths.Add(normalized)) {
        continue;
      }
      ModContainer container =
          ModContainer.CreateIfSourceTypeIsUnderstood(entry, logger, traceLog);
      if (container != null) {
        directMods.Add(container);
      }
    }
    return directMods;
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
