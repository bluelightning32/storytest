using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Vintagestory;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.Common;
using Vintagestory.Essentials;
using Vintagestory.GameContent;
using Vintagestory.Server;
using Vintagestory.Server.Systems;
using Vintagestory.ServerMods;

namespace Delightful.StoryTest;

public class ServerOptions {
  /// <summary>
  /// Environment variable read once when <see cref="ServerOptions"/> is first
  /// accessed to initialize <see cref="MaxTier"/> (for example,
  /// <c>STORYTEST_MAX_TIER=2</c>).
  /// </summary>
  public const string MaxTierEnvironmentVariable = "STORYTEST_MAX_TIER";

  /// <summary>
  /// In-process maximum tier limit. Initialized from
  /// <see cref="MaxTierEnvironmentVariable"/> (defaulting to
  /// <see cref="int.MaxValue"/>, meaning no limit) when
  /// <see cref="ServerOptions"/> is first accessed, and can be overridden later
  /// in code. Any <see cref="TestServer"/> started with <see cref="Tier"/>
  /// greater than this value invokes <see cref="SkipHandler"/> before booting
  /// Vintage Story.
  /// </summary>
  public static int MaxTier { get; set; }

  /// <summary>
  /// Callback invoked with the skip reason when <see cref="Tier"/> exceeds
  /// <see cref="MaxTier"/>. The callback must throw the active test
  /// framework's skip exception. Defaults to StoryTest's built-in handler,
  /// which detects MSTest, NUnit, TUnit, or xUnit v3 at runtime.
  /// </summary>
  /// <exception cref="ArgumentNullException">Thrown when set to
  /// <c>null</c>.</exception>
  public Action<string> SkipHandler {
  get;
    set {
      ArgumentNullException.ThrowIfNull(value);
      field = value;
    }
  } = TestSkipper.Skip;

  /// <summary>
  /// StoryTest subset tier required by this server configuration. Defaults to
  /// 2 to match <see cref="EmptyWorld"/> (<c>new ServerOptions()</c>). The
  /// other static preset factory methods assign their tier when constructing
  /// the options object: 1 in <see cref="AssetsOnly"/>, 3 in
  /// <see cref="SuperflatWorld"/>(<c>false</c>), 4 in
  /// <see cref="SuperflatWorld"/>(<c>true</c>), and 5 in
  /// <see cref="StandardWorld"/>.
  /// </summary>
  public int Tier { get; private set; } = 2;

  static ServerOptions() {
    MaxTier = ParseMaxTier(
        Environment.GetEnvironmentVariable(MaxTierEnvironmentVariable));
  }

  /// <summary>
  /// <para>Paths that contain an assets folder. The server will try to load the
  /// assets in these folders, if the filter allows it too.</para>
  ///
  /// <para>If this is null, ResolvePaths will try to guess the folders in a few
  /// ways.
  /// 1. The ASSET_ORIGINS environmental variable, if set.
  /// 2. Parent directories of all loaded assemblies that contain a resources or
  /// an assets folder. Only some parent directories are searched, based on how
  /// most mod build systems organize their bin directory within a solution.
  /// </para>
  /// </summary>
  public string[] AssetOrigins = null;

  /// <summary>
  /// Additional external mod paths loaded by both <see cref="TestServer"/> and
  /// <see cref="TestClient"/>. StoryTest inspects each path on disk to detect
  /// how to load it:
  /// <list type="bullet">
  /// <item><description>An individual mod file (<c>.zip</c>, <c>.dll</c>, or
  /// <c>.cs</c>) is loaded directly without loading sibling files in the same
  /// directory (<c>.zip</c> archives are extracted into StoryTest's temporary
  /// data folder).</description></item>
  /// <item><description>A directory containing <c>modinfo.json</c> is loaded
  /// directly in place as a single mod folder.</description></item>
  /// <item><description>A directory without <c>modinfo.json</c> is added to
  /// <see cref="ModLoader"/>'s mod search paths (matching Vintage Story's
  /// <c>--addModPath</c>).</description></item>
  /// </list>
  /// Entries are validated upfront when constructing <see cref="TestServer"/>:
  /// missing paths throw <see cref="FileNotFoundException"/>, and null,
  /// whitespace, or unsupported file extensions throw
  /// <see cref="ArgumentException"/>.
  /// </summary>
  public List<string> AdditionalModPaths = [];

  /// <summary>
  /// Base names (filenames without the directory) of block json files that are
  /// allowed to be loaded. The DisallowByDefault variable controls what happens
  /// when this is null.
  /// </summary>
  public HashSet<string> AllowedBlockFiles = null;
  /// <summary>
  /// Base names (filenames without the directory) of item json files that are
  /// allowed to be loaded. The DisallowByDefault variable controls what happens
  /// when this is null.
  /// </summary>
  public HashSet<string> AllowedItemFiles = null;

  /// <summary>
  /// Base names (filenames without the directory) of allowed json files for
  /// asset categories that do not have a more specific variable. The
  /// DisallowByDefault variable controls what happens when this is null.
  /// </summary>
  public Dictionary<AssetCategory, HashSet<string>> OtherAllowedAssetFiles = [];

  /// <summary>
  /// Controls what happens when the allowed hashset for some asset category is
  /// null. When DisallowByDefault is true, null is treated as an empty hash
  /// set. When DisallowByDefault is false, null is treated as allow everything.
  /// DisallowByDefault defaults to true to speed up the unit test boot time.
  /// DisallowByDefault is always treated as false for the worldproperties and
  /// config categories.
  /// </summary>
  public bool DisallowByDefault = true;

  /// <summary>
  /// Replacement logger used by <see cref="TestServer"/>. Defaults to a
  /// <see cref="TestLogger"/> that captures all Vintage Story log messages in
  /// memory without writing log files to disk. Set this to <c>null</c> to rely
  /// on Vintage Story's default file logging.
  /// </summary>
  public Logger Logger = new TestLogger();

  /// <summary>
  /// Server systems allowed to start. Any system that inherits from a type in
  /// this list is allowed to stay in the server. If a system matches both the
  /// allowlist and denylist, then the allowlist wins.
  /// </summary>
  public List<Type> AllowSystems = [];

  /// <summary>
  /// Server systems to disallow from starting. Any system that inherits from a
  /// type in this list is removed from the server at start up. If a system
  /// matches both the allowlist and denylist, then the allowlist wins. By
  /// default, only <see cref="ServerSystemUpnp"/> is denied so all other safe
  /// server systems run.
  /// </summary>
  public List<Type> DenySystems = [typeof(ServerSystemUpnp)];

  /// <summary>
  /// Mod systems allowed to start from <c>VSEssentials</c>,
  /// <c>VSSurvivalMod</c>, <c>VSCreativeMod</c>, and loaded mods. Any system
  /// that inherits from a type in this list is allowed. If a system matches
  /// both <see cref="AllowModSystems"/> and <see cref="DenyModSystems"/>,
  /// <see cref="AllowModSystems"/> wins.
  /// </summary>
  public List<Type> AllowModSystems = [];

  /// <summary>
  /// Mod systems to disallow from starting. Any system that inherits from a
  /// type in this list is removed before <c>ModRunPhase.Pre</c>. If a system
  /// matches both <see cref="AllowModSystems"/> and
  /// <see cref="DenyModSystems"/>, <see cref="AllowModSystems"/> wins. Defaults
  /// to the standard-terrain survival worldgen systems and vanilla-block
  /// dependent systems so <c>new ServerOptions()</c> matches Tier 2
  /// (<see cref="EmptyWorld"/>).
  /// </summary>
  public List<Type> DenyModSystems = [..FilteredAssetIncompatibleModSystems];

  /// <summary>
  /// When true, starts Vintage Story's dedicated server background threads for
  /// enabled systems. Set to false in asset-only tests (such as
  /// <see cref="AssetsOnly"/>) so no background server threads are spawned.
  /// </summary>
  public bool StartServerThreads = true;

  /// <summary>
  /// When true, loads <c>VSCreativeMod.dll</c> alongside <c>VSEssentials</c>
  /// and <c>VSSurvivalMod</c>, enabling <c>GenBlockLayersFlat</c>,
  /// <c>GenLightCreative</c>, and <c>WorldEdit</c>. Requires worldgen assets
  /// (such as <c>layers.json</c>) to be allowed; enabled automatically by
  /// <see cref="SuperflatWorld"/>.
  /// </summary>
  public bool LoadCreativeMod = false;

  /// <summary>
  /// When true, reloads localization files from <c>AssetManager</c> via
  /// <c>Lang.Load</c> so mod <c>lang/*.json</c> files and patched translations
  /// are applied. Defaults to false (<c>Lang.PreLoad</c> still loads base
  /// <c>assets/game/lang/en.json</c> keys); enabled automatically by
  /// <see cref="SuperflatWorld"/> when <c>allowByDefault</c> is <c>true</c>.
  /// </summary>
  public bool LoadLang = false;

  // Default to "surviveandbuild" because SaveGame.SetNewWorldConfig requires a
  // playstyle defined by a loaded mod: VSSurvivalMod defines "surviveandbuild"
  // on all tiers, whereas "creativebuilding" is defined only by VSCreativeMod
  // (omitted on Tiers 1-2; enabled by SuperflatWorld).
  public StartServerArgs ServerArgs =
      new() { PlayStyle = "surviveandbuild", WorldType = "superflat",
              WorldConfiguration = new JsonObject(new JObject()) };

  // Survival standard-terrain worldgen systems and vanilla-block dependent
  // systems that throw during StartServerSide when DisallowByDefault is true
  // (requiring unfiltered worldgen/*.json, snowblock-meltable.json, or
  // fire.json).
  private static readonly Type[] FilteredAssetIncompatibleModSystems = [
    typeof(ModStdWorldGen),
    typeof(ModSystemDevastationEffects),
    typeof(GenMaps),
    typeof(GenLightSurvival),
    typeof(WgenCommands),
    typeof(WgenCommandsExt),
    typeof(ModSystemSnowShoveling),
    typeof(ModSystemFireFromLightning),
  ];

  /// <summary>
  /// Tier 1 preset for fast asset, recipe, and mod-loading tests (including
  /// <see cref="TestServer.ConnectPlayer(string, string,
  /// Vintagestory.API.MathTools.Vec3d)"/> and default player inventories) that
  /// do not need chunks, worldgen, or background server threads.
  /// </summary>
  public static ServerOptions AssetsOnly() {
    return new ServerOptions {
      Tier = 1,
      DisallowByDefault = true,
      StartServerThreads = false,
      LoadCreativeMod = false,
      LoadLang = false,
      AllowSystems =
          [
            typeof(FakeServerSystemHeartbeat),
            typeof(FakeServerSystemModHandler),
            typeof(FakeServerSystemLoadConfig),
            typeof(FakeServerSystemLoadAndSaveGame),
            GetServerSystemType("Vintagestory.Server.ServerSystemCalendar"),
            GetServerSystemType("Vintagestory.Server.ServerSystemCommands"),
            GetServerSystemType("Vintagestory.Server.ServerSystemInventory"),
            typeof(ServerSystemBlockSimulation),
            typeof(ServerSystemRemapperAssistant),
            typeof(ServerSystemBlockIdRemapper),
            typeof(ServerSystemItemIdRemapper),
            typeof(ServerSystemEntityCodeRemapper), typeof(ServerSystemMonitor)
          ],
      DenySystems = [typeof(ServerSystem)],
      DenyModSystems =
          [
                ..FilteredAssetIncompatibleModSystems,
                typeof(PathfindingAsync),
                typeof(LeafBlockDecay),
                typeof(WorldMapManager),
                typeof(ModSystemOreMap),
                typeof(ModSystemEntityOwnership),
                typeof(WeatherSystemServer),
                typeof(WeatherSystemCommands),
          ]
    };
  }

  /// <summary>
  /// Tier 2 preset for fast in-memory world tests with allowlisted vanilla
  /// assets, all safe server systems, all non-worldgen vanilla mod systems,
  /// and chunk relighting enabled. Equivalent to <c>new ServerOptions()</c>.
  /// </summary>
  public static ServerOptions EmptyWorld() { return new ServerOptions(); }

  /// <summary>
  /// Tier 3 (<paramref name="allowByDefault"/> = <c>false</c>) and Tier 4
  /// (<paramref name="allowByDefault"/> = <c>true</c>) preset with all 32
  /// safe core server systems (excluding only <see cref="ServerSystemUpnp"/>)
  /// and all 139 built-in server mod systems from <c>VSEssentials</c>,
  /// <c>VSSurvivalMod</c>, and <c>VSCreativeMod</c>, generating real creative
  /// superflat terrain (<c>rock-claystone</c>, <c>soil-medium-none</c>,
  /// <c>soil-medium-normal</c>).
  /// When <paramref name="allowByDefault"/> is <c>false</c>, keeps
  /// <see cref="DisallowByDefault"/> enabled and <see cref="LoadLang"/>
  /// disabled, allowlisting only the minimal vanilla block and worldgen JSON
  /// files needed for zero-error, zero-warning superflat startup (add extra
  /// files via <c>.Add(...)</c> / <c>.UnionWith(...)</c> on
  /// <see cref="AllowedBlockFiles"/>, <see cref="AllowedItemFiles"/>, and
  /// <see cref="OtherAllowedAssetFiles"/>[<c>AssetCategory.worldgen</c>] rather
  /// than replacing those collections). When <paramref name="allowByDefault"/>
  /// is <c>true</c>, loads all vanilla assets and reloads <c>lang/*.json</c>
  /// via <c>Lang.Load</c>.
  /// </summary>
  public static ServerOptions SuperflatWorld(bool allowByDefault) {
    ServerOptions options = new() { Tier = allowByDefault ? 4 : 3,
                                    DisallowByDefault = !allowByDefault,
                                    StartServerThreads = true,
                                    LoadCreativeMod = true,
                                    LoadLang = allowByDefault,
                                    AllowSystems = [],
                                    DenySystems = [typeof(ServerSystemUpnp)],
                                    AllowModSystems = [],
                                    DenyModSystems = [] };
    options.ServerArgs.PlayStyle = "creativebuilding";
    if (!allowByDefault) {
      options.AllowedBlockFiles = [
        // Superflat worldgen and terrain layers.
        "rock.json", "soil.json", "snowlayer.json", "snowblock.json",
        "snowblock-meltable.json", "glacierice.json", "packedglacierice.json",
        "tallgrass.json", "muddygravel.json",
        // Companions preventing missing-drop, BlockLakeIce, ArtPigment, and
        // ModSystemFireFromLightning startup errors/warnings (or
        // NullReferenceException on water-still-7).
        "fire.json", "glacierice-meltable.json", "water.json",
        "full-plain.json", "full-colored.json", "caveart.json"
      ];
      options.AllowedItemFiles = [
        // Direct block drops from tallgrass and rock.
        "drygrass.json", "stone.json", "gem-rough.json",
        // Transitive smelting, grinding, and crushing targets of stone.json.
        "ingot.json", "salt.json", "lime.json", "quicklime.json",
        "crushed.json", "powder.json", "powder-graded.json",
        // CharacterSystem starting clothes referenced by
        // config/characterclasses.json.
        "arm.json", "emblem.json", "face.json", "foot.json", "hand.json",
        "head.json", "lowerbody.json", "neck.json", "shoulder.json",
        "upperbody.json", "upperbodyover.json", "waist.json"
      ];
      options.OtherAllowedAssetFiles =
          new Dictionary<AssetCategory,
                         HashSet<string>> { [AssetCategory.worldgen] = [
            "layers.json", "global.json", "blocklayers.json", "rockstrata.json",
            "deposits.json", "landforms.json", "geologicprovinces.json",
            "treengenproperties.json"
          ] };
    }
    return options;
  }

  /// <summary>
  /// Tier 5 preset that boots a full in-memory Vintage Story server with
  /// standard survival world generation (<c>WorldType = "standard"</c>,
  /// <c>PlayStyle = "surviveandbuild"</c>), all 32 safe core server systems
  /// (excluding only <see cref="ServerSystemUpnp"/>), all 139 built-in server
  /// mod systems, all vanilla assets (<see cref="DisallowByDefault"/> =
  /// false), and <c>Lang.Load</c> localization. Uses <paramref name="seed"/>
  /// so generated terrain is deterministic across runs.
  /// </summary>
  /// <param name="seed">Deterministic integer world generation seed.</param>
  public static ServerOptions StandardWorld(int seed) {
    ServerOptions options = SuperflatWorld(true);
    options.Tier = 5;
    options.ServerArgs = new StartServerArgs {
      PlayStyle = "surviveandbuild",
      PlayStyleLangCode = "preset-surviveandbuild", WorldType = "standard",
      Seed = seed.ToString(CultureInfo.InvariantCulture),
      WorldConfiguration = new JsonObject(new JObject())
    };
    return options;
  }

  public string[] ResolvePaths() {
    return AssetOrigins ?? GetDefaultAssetOrigins();
  }

  public Dictionary<AssetCategory, HashSet<string>> ResolveAllowLists() {
    Dictionary<AssetCategory, HashSet<string>> result =
        OtherAllowedAssetFiles.ToDictionary();
    result[AssetCategory.blocktypes] = AllowedBlockFiles;
    result[AssetCategory.itemtypes] = AllowedItemFiles;
    // Iterating a dictionary while removing elements is safe in .NET 3.0+.
    foreach (KeyValuePair<AssetCategory, HashSet<string>> entry in result) {
      if (entry.Value is null) {
        result.Remove(entry.Key);
      }
    }
    if (DisallowByDefault) {
      foreach (AssetCategory category in AssetCategory.categories.Values) {
        if (!result.ContainsKey(category) &&
            category != AssetCategory.worldproperties &&
            category != AssetCategory.config) {
          // Match nothing
          result.Add(category, []);
        }
      }
    }
    return result;
  }

  static private string[] GetDefaultAssetOrigins() {
    string env = Environment.GetEnvironmentVariable("ASSET_ORIGINS");
    if (env != null) {
      return env.Split(Path.PathSeparator,
                       StringSplitOptions.RemoveEmptyEntries |
                           StringSplitOptions.TrimEntries);
    }

    HashSet<string> candidates =
        [..AppDomain.CurrentDomain.GetAssemblies().SelectMany<Assembly, string>(
            assembly => GetModSearchPaths(assembly.Location))];
    List<string> result = [];
    foreach (string candidate in candidates) {
      string assetsPath = Path.Combine(candidate, "assets");
      if (Directory.Exists(assetsPath)) {
        result.Add(candidate);
      }
    }
    return [..result];
  }

  static internal IEnumerable<string> GetModSearchPaths(string assemblyPath) {
    if (assemblyPath.Length == 0) {
      // Some assemblies such as HarmonySharedState do not have a location.
      // Since it is created by Mono.Cecil instead of System.Reflection.Emit,
      // its IsDynamic is also false.
      yield break;
    }
    string dir = Path.GetDirectoryName(assemblyPath);
    yield return dir;
    if (Path.GetFileName(dir).StartsWith("net")) {
      dir = Path.GetDirectoryName(dir);
      yield return dir;
    } else if (Path.GetFileName(dir) == "mod") {
      // Example: modname/bin/Debug/Mods/mod/modname.dll
      dir = Path.GetDirectoryName(dir);
      if (Path.GetFileName(dir) != "Mods") {
        yield break;
      }
      dir = Path.GetDirectoryName(dir);
    }

    if (!(new string[] { "Debug", "Release" })
             .Contains(Path.GetFileName(dir))) {
      yield break;
    }
    dir = Path.GetDirectoryName(dir);
    yield return dir;

    if (Path.GetFileName(dir) != "bin") {
      yield break;
    }
    dir = Path.GetDirectoryName(dir);
    yield return dir;
    yield return Path.Combine(dir, "resources");

    // go up beyond the src/test directory
    dir = Path.GetDirectoryName(dir);
    yield return dir;
    yield return Path.Combine(dir, "resources");
  }

  public bool IsServerSystemAllowed(Type systemType) {
    return IsTypeAllowed(systemType, AllowSystems, DenySystems);
  }

  /// <summary>
  /// Returns true if <paramref name="modSystemType"/> should be enabled
  /// according to <see cref="AllowModSystems"/> and
  /// <see cref="DenyModSystems"/>.
  /// </summary>
  public bool IsModSystemAllowed(Type modSystemType) {
    return IsTypeAllowed(modSystemType, AllowModSystems, DenyModSystems);
  }

  /// <summary>
  /// Validates JSON syntax across all <c>*.json</c> files found under the mod
  /// asset directories returned by <see cref="ResolvePaths"/> without starting
  /// Vintage Story, and returns any syntax errors found.
  /// </summary>
  public ImmutableList<JsonValidationError> FindJsonErrors() {
    ImmutableList<JsonValidationError>.Builder errors =
        ImmutableList.CreateBuilder<JsonValidationError>();
    foreach (string file in EnumerateModJsonFiles()) {
      ValidateSingleJsonFile(file, errors);
    }
    return errors.ToImmutable();
  }

  /// <summary>
  /// Validates JSON syntax across all <c>*.json</c> files found under the mod
  /// asset directories returned by <see cref="ResolvePaths"/> without starting
  /// Vintage Story. Throws <see cref="InvalidDataException"/> if any file fails
  /// to parse or contains trailing non-comment text, and returns the total
  /// number of validated files.
  /// </summary>
  public int ValidateJsonFiles() {
    int validated = 0;
    ImmutableList<JsonValidationError>.Builder errors =
        ImmutableList.CreateBuilder<JsonValidationError>();
    foreach (string file in EnumerateModJsonFiles()) {
      ValidateSingleJsonFile(file, errors);
      ++validated;
    }

    if (errors.Count > 0) {
      string details =
          string.Join(Environment.NewLine,
                      errors.Select(e => $"  {e.FilePath}: {e.Message}"));
      throw new InvalidDataException(
          $"JSON validation failed for {errors.Count} file(s):" +
          Environment.NewLine + details);
    }
    return validated;
  }

  private IEnumerable<string> EnumerateModJsonFiles() {
    HashSet<string> seen = new(StringComparer.Ordinal);
    foreach (string origin in ResolvePaths()) {
      if (string.IsNullOrWhiteSpace(origin) || !Directory.Exists(origin)) {
        continue;
      }

      // Scan origin/assets/ and origin/modinfo.json when an assets/ folder
      // exists so build outputs (bin/, obj/) sitting next to assets/ in
      // vsmodtemplate layouts are not scanned as mod assets.
      string assetsDir = Path.Combine(origin, "assets");
      if (Directory.Exists(assetsDir)) {
        string modInfo = Path.Combine(origin, "modinfo.json");
        if (File.Exists(modInfo) && seen.Add(Path.GetFullPath(modInfo))) {
          yield return modInfo;
        }
        foreach (string file in Directory.EnumerateFiles(
                     assetsDir, "*.json", SearchOption.AllDirectories)) {
          if (seen.Add(Path.GetFullPath(file))) {
            yield return file;
          }
        }
      } else {
        foreach (string file in Directory.EnumerateFiles(
                     origin, "*.json", SearchOption.AllDirectories)) {
          if (seen.Add(Path.GetFullPath(file))) {
            yield return file;
          }
        }
      }
    }
  }

  private static void
  ValidateSingleJsonFile(string file,
                         ImmutableList<JsonValidationError>.Builder errors) {
    try {
      using StreamReader stream = File.OpenText(file);
      using JsonTextReader reader = new(stream);
      JsonLoadSettings settings =
          new() { CommentHandling = CommentHandling.Ignore };
      JToken.ReadFrom(reader, settings);
      while (reader.Read()) {
        if (reader.TokenType != JsonToken.Comment) {
          errors.Add(new JsonValidationError(
              file,
              $"Unexpected trailing JSON token '{reader.TokenType}' at line " +
                  $"{reader.LineNumber}, position {reader.LinePosition}."));
          return;
        }
      }
    } catch (JsonException ex) {
      errors.Add(new JsonValidationError(file, ex.Message));
    }
  }

  internal static bool IsTypeAllowed(Type type, List<Type> allowList,
                                     List<Type> denyList) {
    foreach (Type allowed in allowList) {
      if (allowed.IsAssignableFrom(type)) {
        return true;
      }
    }
    foreach (Type denied in denyList) {
      if (denied.IsAssignableFrom(type)) {
        return false;
      }
    }
    // Systems that match neither list are allowed.
    return true;
  }

  /// <summary>
  /// Enables forwarding Vintage Story logs to <paramref name="writeLine"/>
  /// (for example, MSTest's <c>TestContext.WriteLine</c>, xUnit's
  /// <c>ITestOutputHelper.WriteLine</c>, NUnit's
  /// <c>TestContext.Out.WriteLine</c>, or <c>Console.WriteLine</c>).
  /// </summary>
  /// <param name="writeLine">Callback invoked with each formatted log
  /// line.</param>
  public void LogTo(Action<string> writeLine) {
    ArgumentNullException.ThrowIfNull(writeLine);
    if (Logger is not TestLogger testLogger) {
      testLogger = new TestLogger();
      Logger = testLogger;
    }
    testLogger.EnableOutput(writeLine, true);
  }

  /// <summary>
  /// Convenience wrapper around <see cref="LogTo"/> that forwards Vintage
  /// Story logs to the active test framework's static <c>TestContext</c>
  /// (MSTest 3.8+/4, NUnit 3/4, xUnit v3, or TUnit) detected at runtime.
  /// Throws <see cref="InvalidOperationException"/> if no supported framework
  /// context is loaded; use <see cref="LogTo"/> directly in those
  /// environments.
  /// </summary>
  public void LogToTestContext() {
    if (Logger is not TestLogger testLogger) {
      testLogger = new TestLogger();
      Logger = testLogger;
    }
    testLogger.EnableTestContextLogging(true);
  }

  internal static int ParseMaxTier(string raw) {
    if (string.IsNullOrWhiteSpace(raw)) {
      return int.MaxValue;
    }

    if (int.TryParse(raw.Trim(), NumberStyles.Integer,
                     CultureInfo.InvariantCulture, out int parsed)) {
      return parsed;
    }

    throw new InvalidOperationException(
        $"Invalid {MaxTierEnvironmentVariable} value '{raw}': expected an " +
        "integer tier number (for example, 2).");
  }

  private static Type GetServerSystemType(string fullName) {
    return typeof(ServerMain).Assembly.GetType(fullName, throwOnError: true);
  }
}
