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
}
