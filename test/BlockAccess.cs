using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Server;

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
    IServerMapChunk mapChunk = sapi.WorldManager.GetMapChunk(0, 0);
    Assert.IsNotNull(mapChunk);
    IMapRegion mapRegion = sapi.WorldManager.GetMapRegion(0, 0);
    Assert.IsNotNull(mapRegion);
  }

  [TestMethod]
  public void PauseAndUnpauseChunkDBThread() {
    using TestServer server = new();
    Assert.IsFalse(server.SetChunkDBThreadPaused(true));

    ICoreServerAPI sapi = server.Api;
    sapi.WorldManager.UnloadChunkColumn(0, 0);
    Assert.IsNull(sapi.WorldManager.GetChunk(0, 0, 0));

    bool loaded = false;
    sapi.WorldManager.LoadChunkColumnPriority(
        0, 0, new ChunkLoadOptions() { OnLoaded = () => loaded = true });
    Assert.IsFalse(server.RunMainTasksUntil(10, () => loaded));

    Assert.IsTrue(server.SetChunkDBThreadPaused(false));
    Assert.IsTrue(server.RunMainTasksUntil(10000, () => loaded));
    Assert.IsNotNull(sapi.WorldManager.GetChunk(0, 0, 0));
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

  /// <summary>
  /// Verifies that blocks can be set and read back through the world's block
  /// accessor.
  /// </summary>
  [TestMethod]
  public void GetSetBlockAt() {
    ServerOptions options = new() { AllowedBlockFiles = ["rock.json"] };
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Block andesite =
        server.World.GetBlock(new AssetLocation("game:rock-andesite"));

    BlockPos pos = new(1, 1, 1);
    ICoreServerAPI sapi = server.Api;
    sapi.WorldManager.LoadChunkColumnPriority(
        pos.X / server.Server.WorldMap.ChunkSize,
        pos.Y / server.Server.WorldMap.ChunkSize);
    server.LoadChunksInline();
    Block block = server.World.BlockAccessor.GetBlock(pos);
    Assert.IsNotNull(block);

    Block newBlock = block == granite ? andesite : granite;
    server.World.BlockAccessor.SetBlock(newBlock.Id, pos);
    Assert.AreEqual(newBlock, server.World.BlockAccessor.GetBlock(pos));

    // Wait for the chunk to be relit or for the server to crash.
    Assert.IsTrue(server.RunMainTasksUntil(
        5000, () => !sapi.WorldManager.GetChunk(pos).Lighting.IsNull ||
                    server.Server.DidExit()));
    // Verify that the server did not crash during the relight.
    Assert.IsFalse(server.Server.DidExit());
  }

  /// <summary>
  /// Verifies that setting a block works without the relight system.
  /// </summary>
  [TestMethod]
  public void SetBlockAtWithoutRelight() {
    ServerOptions options = new() { AllowedBlockFiles = ["rock.json"] };
    options.DenySystems.Add(typeof(ServerSystemRelight));
    options.AllowSystems.RemoveAll(
        (Type system) => system.IsAssignableTo(typeof(ServerSystemRelight)));
    using TestServer server = new(options);

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Block andesite =
        server.World.GetBlock(new AssetLocation("game:rock-andesite"));

    BlockPos pos = new(1, 1, 1);
    ICoreServerAPI sapi = server.Api;
    sapi.WorldManager.LoadChunkColumnPriority(
        pos.X / server.Server.WorldMap.ChunkSize,
        pos.Y / server.Server.WorldMap.ChunkSize);
    server.LoadChunksInline();
    Block block = server.World.BlockAccessor.GetBlock(pos);
    Assert.IsNotNull(block);
    Block newBlock = block == granite ? andesite : granite;
    server.World.BlockAccessor.SetBlock(newBlock.Id, pos);
    // Verify that the relight did not somehow run and crash the server.
    Assert.IsFalse(server.Server.DidExit());
  }
}
