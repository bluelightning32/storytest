using System.IO.Compression;

using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;

namespace Delightful.StoryTest.Test;

[TestClass]
public class ExternalModsTest {
  [TestMethod]
  public void LoadsExternalContentZipModAssetsAndLang() {
    using TempDir temp = new();
    const string langJson = "{ \"item-widget\": \"External Widget\" }";
    string zipPath = CreateContentModZip(
        temp.Path, "extcontent", "extcontent_1.0.0.zip", itemCode: "widget",
        maxStackSize: 32,
        extraEntries: new Dictionary<
            string, string> { ["assets/extcontent/lang/en.json"] = langJson });

    ServerOptions options = ServerOptions.AssetsOnly();
    options.LoadLang = true;
    options.DisallowByDefault = true;
    options.AdditionalModPaths.Add(zipPath);

    using TestServer server = new(options);

    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected server errors:\n" +
                       string.Join("\n", server.Logger.Errors));
    Assert.IsTrue(server.Api.ModLoader.IsModEnabled("extcontent"));
    Item widget = server.World.GetItem(new AssetLocation("extcontent:widget"));
    Assert.IsNotNull(widget);
    Assert.AreEqual(32, widget.MaxStackSize);
    Assert.AreEqual("External Widget", Lang.Get("extcontent:item-widget"));
  }

  [TestMethod]
  public void SingleZipPathDoesNotLoadSiblingZipsInSameFolder() {
    using TempDir temp = new();
    string alphaZip = CreateContentModZip(temp.Path, "extalpha",
                                          "extalpha_1.0.0.zip", "alpha", 16);
    _ = CreateContentModZip(temp.Path, "extbeta", "extbeta_1.0.0.zip", "beta",
                            16);

    ServerOptions options = ServerOptions.AssetsOnly();
    options.AdditionalModPaths.Add(alphaZip);

    using TestServer server = new(options);

    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected server errors:\n" +
                       string.Join("\n", server.Logger.Errors));
    Assert.IsTrue(server.Api.ModLoader.IsModEnabled("extalpha"));
    Assert.IsNotNull(server.World.GetItem(new AssetLocation("extalpha:alpha")));
    Assert.IsFalse(server.Api.ModLoader.IsModEnabled("extbeta"));
    Assert.IsNull(server.World.GetItem(new AssetLocation("extbeta:beta")));
  }

  [TestMethod]
  public void LoadsUnpackedModDirectoryAndSearchDirectory() {
    using TempDir temp = new();
    string folderModDir = Path.Combine(temp.Path, "extfolder");
    string folderItemDir =
        Path.Combine(folderModDir, "assets", "extfolder", "itemtypes");
    Directory.CreateDirectory(folderItemDir);
    File.WriteAllText(Path.Combine(folderModDir, "modinfo.json"),
                      CreateModInfoJson("extfolder"));
    File.WriteAllText(Path.Combine(folderItemDir, "token.json"),
                      "{ \"code\": \"token\", \"maxstacksize\": 8 }");

    string searchDir = Path.Combine(temp.Path, "search-mods");
    Directory.CreateDirectory(searchDir);
    _ = CreateContentModZip(searchDir, "extsearcha", "extsearcha_1.0.0.zip",
                            "itema", 4);
    _ = CreateContentModZip(searchDir, "extsearchb", "extsearchb_1.0.0.zip",
                            "itemb", 12);

    ServerOptions options = ServerOptions.AssetsOnly();
    // Append a trailing directory separator to verify normalization before
    // ModContainer.Unpack computes relative paths.
    options.AdditionalModPaths.Add(folderModDir + Path.DirectorySeparatorChar);
    options.AdditionalModPaths.Add(searchDir);

    using TestServer server = new(options);

    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected server errors:\n" +
                       string.Join("\n", server.Logger.Errors));
    Assert.IsTrue(server.Api.ModLoader.IsModEnabled("extfolder"));
    Assert.IsNotNull(
        server.World.GetItem(new AssetLocation("extfolder:token")));
    Assert.IsTrue(server.Api.ModLoader.IsModEnabled("extsearcha"));
    Assert.IsNotNull(
        server.World.GetItem(new AssetLocation("extsearcha:itema")));
    Assert.IsTrue(server.Api.ModLoader.IsModEnabled("extsearchb"));
    Assert.IsNotNull(
        server.World.GetItem(new AssetLocation("extsearchb:itemb")));
  }

  [TestMethod]
  public void AppliesExternalModWorldConfigDefaultsOnNewWorld() {
    using TempDir temp = new();
    const string worldConfigJson = @"{
  ""worldConfigAttributes"": [
    { ""code"": ""extBool"", ""dataType"": ""bool"", ""default"": ""true"" },
    { ""code"": ""extCount"", ""dataType"": ""intinput"", ""default"": ""7"" },
    { ""code"": ""extLabel"", ""dataType"": ""string"", ""default"": ""hello"" }
  ]
}";
    // Vintage Story's TranslationService.PreLoadModWorldConfig scans
    // assets/game/lang for worldconfig-<locale>.json whenever a mod includes
    // worldconfig.json and logs an error if that folder is missing.
    string zipPath = CreateContentModZip(
        temp.Path, "extcfg", "extcfg_1.0.0.zip", itemCode: "badge",
        maxStackSize: 1,
        extraEntries: new Dictionary<
            string, string> { ["worldconfig.json"] = worldConfigJson,
                              ["assets/game/lang/worldconfig-en.json"] =
                                  "{}" });

    ServerOptions defaultsOptions = ServerOptions.AssetsOnly();
    defaultsOptions.AdditionalModPaths.Add(zipPath);
    using (TestServer server = new(defaultsOptions)) {
      Assert.IsEmpty(server.Logger.Errors,
                     "Unexpected server errors:\n" +
                         string.Join("\n", server.Logger.Errors));
      Assert.IsTrue(server.World.Config.GetBool("extBool"));
      Assert.AreEqual(7, server.World.Config.GetAsInt("extCount"));
      Assert.AreEqual("hello", server.World.Config.GetString("extLabel"));
    }

    ServerOptions overrideOptions = ServerOptions.AssetsOnly();
    overrideOptions.AdditionalModPaths.Add(zipPath);
    overrideOptions.ServerArgs.WorldConfiguration = JsonObject.FromJson(
        "{ \"extBool\": false, \"extCount\": 42, \"extLabel\": \"override\" }");
    using (TestServer server = new(overrideOptions)) {
      Assert.IsEmpty(server.Logger.Errors,
                     "Unexpected server errors:\n" +
                         string.Join("\n", server.Logger.Errors));
      Assert.IsFalse(server.World.Config.GetBool("extBool"));
      Assert.AreEqual(42, server.World.Config.GetAsInt("extCount"));
      Assert.AreEqual("override", server.World.Config.GetString("extLabel"));
    }
  }

  [TestMethod]
  public void ValidatesAdditionalModPathsUpfront() {
    using TempDir temp = new();
    string missingFile = Path.Combine(temp.Path, "does-not-exist.zip");
    string missingDir = Path.Combine(temp.Path, "does-not-exist-dir");
    string textFile = Path.Combine(temp.Path, "notes.txt");
    string folderExtFile = Path.Combine(temp.Path, "fake.folder");
    string noExtFile = Path.Combine(temp.Path, "README");
    File.WriteAllText(textFile, "not a mod");
    File.WriteAllText(folderExtFile, "not a mod");
    File.WriteAllText(noExtFile, "not a mod");

    ServerOptions missingFileOptions = ServerOptions.AssetsOnly();
    missingFileOptions.AdditionalModPaths.Add(missingFile);
    Assert.ThrowsExactly<FileNotFoundException>(
        () => new TestServer(missingFileOptions));

    ServerOptions missingDirOptions = ServerOptions.AssetsOnly();
    missingDirOptions.AdditionalModPaths.Add(missingDir);
    Assert.ThrowsExactly<FileNotFoundException>(
        () => new TestServer(missingDirOptions));

    foreach (string badPath in new string[] { textFile, folderExtFile,
                                              noExtFile, null, "", "   " }) {
      ServerOptions options = ServerOptions.AssetsOnly();
      options.AdditionalModPaths.Add(badPath);
      Assert.ThrowsExactly<ArgumentException>(() => new TestServer(options));
    }
  }

  [TestMethod]
  public void RejectsUndefinedPlayStyleWithActionableError() {
    ServerOptions options = ServerOptions.AssetsOnly();
    options.ServerArgs.PlayStyle = "creativebuilding";

    InvalidOperationException ex =
        Assert.ThrowsExactly<InvalidOperationException>(
            () => new TestServer(options));
    Assert.Contains("creativebuilding", ex.Message);
    Assert.Contains("LoadCreativeMod", ex.Message);
  }

  /// <summary>
  /// Creates a minimal synthetic content mod <c>.zip</c> archive containing
  /// <c>modinfo.json</c>, a single item definition, and any extra entries.
  /// </summary>
  /// <param name="directory">Directory in which to create the archive.</param>
  /// <param name="modId">Mod identifier written into <c>modinfo.json</c> and
  /// used as the asset domain.</param>
  /// <param name="fileName">Output <c>.zip</c> file name inside
  /// <paramref name="directory"/>.</param>
  /// <param name="itemCode">Item code for the generated itemtype JSON.</param>
  /// <param name="maxStackSize">Maximum stack size for the generated
  /// item.</param>
  /// <param name="extraEntries">Optional map of archive entry paths to file
  /// contents to include alongside the generated files.</param>
  /// <returns>The full path to the created <c>.zip</c> archive.</returns>
  private static string
  CreateContentModZip(string directory, string modId, string fileName,
                      string itemCode, int maxStackSize,
                      Dictionary<string, string> extraEntries = null) {
    string zipPath = Path.Combine(directory, fileName);
    using FileStream fs = File.Create(zipPath);
    using ZipArchive archive = new(fs, ZipArchiveMode.Create);

    WriteZipEntry(archive, "modinfo.json", CreateModInfoJson(modId));
    string itemJson =
        $"{{ \"code\": \"{itemCode}\", \"maxstacksize\": {maxStackSize} }}";
    WriteZipEntry(archive, $"assets/{modId}/itemtypes/{itemCode}.json",
                  itemJson);

    if (extraEntries != null) {
      foreach (KeyValuePair<string, string> entry in extraEntries) {
        WriteZipEntry(archive, entry.Key, entry.Value);
      }
    }
    return zipPath;
  }

  private static void WriteZipEntry(ZipArchive archive, string entryName,
                                    string contents) {
    ZipArchiveEntry entry = archive.CreateEntry(entryName);
    using StreamWriter writer = new(entry.Open());
    writer.Write(contents);
  }

  private static string CreateModInfoJson(string modId) {
    return $@"{{
  ""type"": ""content"",
  ""modid"": ""{modId}"",
  ""name"": ""Test Mod {modId}"",
  ""authors"": [""StoryTest""],
  ""description"": ""Synthetic external test mod"",
  ""version"": ""1.0.0"",
  ""dependencies"": {{ ""game"": """" }}
}}";
  }

  private sealed class TempDir : IDisposable {
    public string Path {
      get;
    } = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                               "external-mods-test-" +
                                   Guid.NewGuid().ToString("N"));

    public TempDir() { Directory.CreateDirectory(Path); }

    public void Dispose() {
      if (Directory.Exists(Path)) {
        Directory.Delete(Path, recursive: true);
      }
    }
  }
}
