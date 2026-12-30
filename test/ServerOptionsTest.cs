using System.Collections.Immutable;

namespace Delightful.StoryTest.Test;

[TestClass]
public class ServerOptionsTest {
  [TestMethod]
  public void FindsAssetsInGourmandLayout() {
    string repoPath = Path.Combine("home", "user", "parent", "git_repo");
    string assemblyPath = Path.Combine(repoPath, "src", "bin", "Debug",
                                       "net10.0", "gourmand.dll");

    HashSet<string> searchPaths =
        [..ServerOptions.GetModSearchPaths(assemblyPath)];
    Assert.Contains(Path.Combine(repoPath, "resources"), searchPaths);
  }

  [TestMethod]
  public void FindsAssetsInStandardLayout() {
    // Mods with the layout were probably created from the official Vintage
    // Story mod template.
    string repoPath = Path.Combine("home", "user", "parent", "git_repo");
    string assemblyPath = Path.Combine(repoPath, "modname", "bin", "Debug",
                                       "Mods", "mod", "modname.dll");

    HashSet<string> searchPaths =
        [..ServerOptions.GetModSearchPaths(assemblyPath)];
    // The assets folder is copied to the mod folder with the assembly.
    Assert.Contains(
        Path.Combine(repoPath, "modname", "bin", "Debug", "Mods", "mod"),
        searchPaths);
    // The original assets folder is typically located here.
    Assert.Contains(Path.Combine(repoPath, "modname"), searchPaths);
    // The alchemy mod puts the original assets folder here.
    Assert.Contains(Path.Combine(repoPath, "resources"), searchPaths);
  }

  [TestMethod]
  public void GetModSearchPathsIgnoresEmpyString() {
    Assert.IsEmpty(ServerOptions.GetModSearchPaths(""));
  }

  [TestMethod]
  public void ValidateJsonFilesAcceptsValidJsonAndRejectsSyntaxErrors() {
    string tempRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                                   "json-test-" + Guid.NewGuid().ToString("N"));
    string assetsDir = Path.Combine(tempRoot, "assets", "samplemod");
    Directory.CreateDirectory(assetsDir);

    try {
      File.WriteAllText(Path.Combine(tempRoot, "modinfo.json"),
                        "{ \"modid\": \"samplemod\" }\n");
      File.WriteAllText(Path.Combine(assetsDir, "valid.json"),
                        "// Vintage Story JSON supports comments\n" +
                            "{ \"code\": \"coin\", \"maxstacksize\": 64 }\n");

      ServerOptions options = new() { AssetOrigins = [tempRoot] };
      Assert.AreEqual(2, options.ValidateJsonFiles());
      Assert.IsEmpty(options.FindJsonErrors());

      // Syntax error in JSON file.
      string brokenPath = Path.Combine(assetsDir, "broken.json");
      File.WriteAllText(brokenPath, "{ \"code\": \"coin\" \"missing\": 1 }");

      // Extra trailing tokens after valid JSON object.
      string trailingPath = Path.Combine(assetsDir, "trailing.json");
      File.WriteAllText(trailingPath, "{ \"code\": \"coin\" } extra");

      ImmutableList<JsonValidationError> errors = options.FindJsonErrors();
      Assert.HasCount(2, errors);
      Assert.Contains((JsonValidationError e) => e.FilePath == brokenPath,
                      errors);
      Assert.Contains((JsonValidationError e) => e.FilePath == trailingPath,
                      errors);

      InvalidDataException ex = Assert.ThrowsExactly<InvalidDataException>(
          () => options.ValidateJsonFiles());
      Assert.Contains("broken.json", ex.Message);
      Assert.Contains("trailing.json", ex.Message);
    } finally {
      if (Directory.Exists(tempRoot)) {
        Directory.Delete(tempRoot, true);
      }
    }
  }

  [TestMethod]
  public void GetValidatedVintageStoryPathReportsClearErrors() {
    string original = Environment.GetEnvironmentVariable("VINTAGE_STORY");
    try {
      Assert.IsTrue(AddVintageStoryPath.TryGetValidatedVintageStoryPath(
          out string validPath, out string validError));
      Assert.AreEqual(original, validPath);
      Assert.IsNull(validError);

      Environment.SetEnvironmentVariable("VINTAGE_STORY", null);
      InvalidOperationException unsetEx =
          Assert.ThrowsExactly<InvalidOperationException>(
              () => AddVintageStoryPath.GetValidatedVintageStoryPath());
      Assert.Contains("VINTAGE_STORY", unsetEx.Message);
      Assert.Contains("not set", unsetEx.Message);

      string badDir =
          Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                       "missing-vs-" + Guid.NewGuid().ToString("N"));
      Environment.SetEnvironmentVariable("VINTAGE_STORY", badDir);
      InvalidOperationException badEx =
          Assert.ThrowsExactly<InvalidOperationException>(
              () => AddVintageStoryPath.GetValidatedVintageStoryPath());
      Assert.Contains("VINTAGE_STORY", badEx.Message);
      Assert.Contains(badDir, badEx.Message);
    } finally {
      Environment.SetEnvironmentVariable("VINTAGE_STORY", original);
    }
  }
}
