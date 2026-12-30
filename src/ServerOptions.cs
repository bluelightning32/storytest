using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using Vintagestory;
using Vintagestory.API.Common;
using Vintagestory.Common;
using Vintagestory.Server;

namespace Delightful.StoryTest;

public class ServerOptions {
  /// <summary>
  /// <para>Paths that contain an assets folder. The server will try to load the
  /// assets in these folders, if the filter allows it too.</para>
  ///
  /// <para>If this is null, ResolvePaths will try to guess the folders in a few
  /// ways.
  /// 1. The ASSET_ORIGINS environmental variable, if set.
  /// 2. Parent directories of all loaded assemblies that contain a resources or
  /// an assets folder. Only some parent directories are searched, based on how
  /// most mod build systems origanize their bin directory within a solution.
  /// </para>
  /// </summary>
  public string[] AssetOrigins = null;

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
  public List<Type> AllowSystems = [
    typeof(FakeServerSystemModHandler), typeof(FakeServerSystemLoadAndSaveGame),
    typeof(ServerSystemLoadConfig), typeof(ServerSystemAutoSaveGame),
    typeof(ServerSystemRelight)
  ];
  /// <summary>
  /// Server systems to disallow from starting. Any system that inherits from a
  /// type in this list is removed from the server at start up. If a system
  /// matches both the allowlist and denylist, then the allowlist wins. By
  /// default, typeof(ServerSystem) is in the list to deny all systems by
  /// default.
  /// </summary>
  public List<Type> DenySystems = [typeof(ServerSystem)];

  public StartServerArgs ServerArgs =
      new() { PlayStyle = "creativebuilding", WorldType = "superflat" };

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
    foreach (Type allowed in AllowSystems) {
      if (allowed.IsAssignableFrom(systemType)) {
        return true;
      }
    }
    foreach (Type denied in DenySystems) {
      if (denied.IsAssignableFrom(systemType)) {
        return false;
      }
    }
    // Types that match neither list are allowed.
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
}
