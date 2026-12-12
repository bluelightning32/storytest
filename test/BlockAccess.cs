using Vintagestory.API.Common;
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

  [TestMethod]
  public void ReloadChunk() {
    ServerOptions options = new() { AllowedBlockFiles = ["rock.json"] };
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    ICoreServerAPI sapi = server.Api;
    sapi.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();
    IServerChunk chunk = sapi.WorldManager.GetChunk(0, 0, 0);
    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Assert.IsNotNull(granite);
    chunk.Unpack();
    chunk.Data[0] = granite.Id;
    chunk.MarkModified();

    // UnloadChunkColumn arguably has a bug where it skips saving the chunk
    // before unloading it. So save all of the dirty chunks before unloading the
    // chunk so that the chunk modification above is not lost.
    server.SaveGameInline();
    sapi.WorldManager.UnloadChunkColumn(0, 0);
    chunk = sapi.WorldManager.GetChunk(0, 0, 0);
    Assert.IsNull(chunk);

    sapi.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    chunk = sapi.WorldManager.GetChunk(0, 0, 0);
    chunk.Unpack();
    Assert.AreEqual(granite.Id, chunk.Data[0]);
  }
}
