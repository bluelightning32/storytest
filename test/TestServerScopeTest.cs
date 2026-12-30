using Vintagestory.API.Config;
using Vintagestory.Server;

namespace Delightful.StoryTest.Test;

[TestClass]
public class TestServerScopeTest {
  [TestMethod]
  public void DisposeIsIdempotentAndRestoresIsolatedDataPath() {
    string originalDataPath = GamePaths.DataPath;
    string isolatedDataPath;

    TestServer server = new();
    isolatedDataPath = GamePaths.DataPath;
    Assert.AreNotEqual(originalDataPath, isolatedDataPath);
    Assert.IsTrue(Directory.Exists(isolatedDataPath));
    // Isolated data lives under the test output folder, never /tmp.
    Assert.StartsWith(
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "storytest-data"),
        isolatedDataPath);

    // FakeServerSystemLoadConfig should never write serverconfig.json to disk.
    server.Server.ConfigNeedsSaving = true;
    server.GetServerSystem<FakeServerSystemLoadConfig>().OnServerTick(0.1f);
    Assert.IsFalse(server.Server.ConfigNeedsSaving);
    Assert.IsFalse(
        File.Exists(Path.Combine(isolatedDataPath, "serverconfig.json")));

    server.Dispose();
    // Double dispose must not throw.
    server.Dispose();

    Assert.AreEqual(originalDataPath, GamePaths.DataPath);
    Assert.IsFalse(Directory.Exists(isolatedDataPath));
  }

  [TestMethod]
  public void
  OverlappingTestServersShareAndCleanUpIsolatedDataPathOutOfOrder() {
    string originalDataPath = GamePaths.DataPath;

    TestServer first = new();
    string firstPath = GamePaths.DataPath;
    TestServer second = new();
    string secondPath = GamePaths.DataPath;

    Assert.AreEqual(firstPath, secondPath);
    Assert.IsTrue(Directory.Exists(firstPath));

    // Dispose out of order (first before second): the shared isolated data
    // directory must stay alive until the last TestServer is disposed, and
    // ServerMain.Logger must be restored to the surviving server's logger.
    first.Dispose();
    Assert.AreEqual(secondPath, GamePaths.DataPath);
    Assert.IsTrue(Directory.Exists(secondPath));
    Assert.AreSame(second.Options.Logger, ServerMain.Logger);

    second.Dispose();
    Assert.AreEqual(originalDataPath, GamePaths.DataPath);
    Assert.IsFalse(Directory.Exists(secondPath));
  }
}
