using Vintagestory.API.Server;

namespace Delightful.StoryTest.Test;

[TestClass]
public class BlockAccess {
  /// <summary>
  /// TestContext automatically populated by MSTest
  /// </summary>
  /// <returns></returns>
  public TestContext TestContext { get; set; }

  [TestMethod]
  public void WorldMap() {
    using TestServer server = new();

    Assert.IsNotNull(server.Server.WorldMap);
    Assert.IsNotNull(server.Server.WorldMap.All);
  }

  [TestMethod]
  public void WorldType() {
    using TestServer server = new();

    Assert.IsNotNull(server.Server.Config.WorldConfig.WorldType);
  }

  [TestMethod]
  public void LoadChunk() {
    using TestServer server = new();
    ICoreServerAPI sapi = server.Api;
    sapi.WorldManager.UnloadChunkColumn(0, 0);
    IServerChunk chunk = sapi.WorldManager.GetChunk(0, 0, 0);
    // On a fresh server, the chunk is empty.
    Assert.IsNull(chunk);

    // Ask to load the chunk.
    bool loaded = false;
    sapi.WorldManager.LoadChunkColumnPriority(
        0, 0, new ChunkLoadOptions() { OnLoaded = () => loaded = true });

    // Wait up to 10 seconds for the chunk to get loaded.
    Assert.IsTrue(server.RunMainTasksUntil(10000, () => loaded));
    chunk = sapi.WorldManager.GetChunk(0, 0, 0);
    Assert.IsNotNull(chunk);
  }

  [TestMethod]
  public void LoadChunkInline() {
    using TestServer server = new();
    server.SetChunkDBThreadPaused(true);

    ICoreServerAPI sapi = server.Api;
    sapi.WorldManager.UnloadChunkColumn(0, 0);
    IServerChunk chunk = sapi.WorldManager.GetChunk(0, 0, 0);
    // On a fresh server, the chunk is empty.
    Assert.IsNull(chunk);

    // Ask to load the chunk.
    bool loaded = false;
    sapi.WorldManager.LoadChunkColumnPriority(
        0, 0, new ChunkLoadOptions() { OnLoaded = () => loaded = true });

    // Verify that the chunk db thread is truly paused by verifying that the
    // chunk does not get loaded on its own.
    Assert.IsFalse(server.RunMainTasksUntil(10, () => loaded));

    server.LoadChunksInline();
    Assert.IsTrue(loaded);

    chunk = sapi.WorldManager.GetChunk(0, 0, 0);
    Assert.IsNotNull(chunk);
  }
}
