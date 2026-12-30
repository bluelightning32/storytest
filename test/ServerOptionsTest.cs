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
