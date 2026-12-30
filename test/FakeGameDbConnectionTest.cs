namespace Delightful.StoryTest.Test;

[TestClass]
public class FakeGameDbConnectionTest {
  /// <summary>
  /// Verifies <c>TestChunkExists</c>, <c>TestMapChunkExists</c>, and
  /// <c>TestMapRegionExists</c> against <see cref="FakeGameDbConnection"/>.
  /// Unlike <c>BlockAccess.ReloadChunk</c> (which exercises chunk data
  /// round-trips via <c>Get*</c>/<c>Set*</c>), this tests the database
  /// existence-query methods (<c>ChunkExists</c>, <c>MapChunkExists</c>, and
  /// <c>MapRegionExists</c>).
  /// </summary>
  [TestMethod]
  public void WorldManagerExistsQueriesUseFakeGameDbConnection() {
    using TestServer server = new();
    server.SetChunkDBThreadPaused(true);

    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    // Despite IWorldManagerAPI's doc comment stating that Test*Exists checks
    // "currently loaded or in the savegame database", ServerSystemSupplyChunks
    // only queries GameDatabase, so loaded-but-unsaved chunks report false
    // until SaveGameInline() persists them.
    bool? chunkExists = null;
    bool? mapChunkExists = null;
    bool? mapRegionExists = null;
    server.Api.WorldManager.TestChunkExists(
        0, 0, 0, (bool exists) => chunkExists = exists);
    server.Api.WorldManager.TestMapChunkExists(
        0, 0, (bool exists) => mapChunkExists = exists);
    server.Api.WorldManager.TestMapRegionExists(
        0, 0, (bool exists) => mapRegionExists = exists);
    // Test*Exists only enqueues requests onto ServerMain.testChunkExistsQueue.
    // While chunkdbthread is paused, LoadChunksInline() runs
    // ServerSystemSupplyChunks.OnSeparateThreadTick() to query GameDatabase and
    // then drains the queued main-thread callbacks, populating the three
    // nullable booleans above.
    server.LoadChunksInline();

    Assert.IsFalse(chunkExists);
    Assert.IsFalse(mapChunkExists);
    Assert.IsFalse(mapRegionExists);

    server.SaveGameInline();

    chunkExists = null;
    mapChunkExists = null;
    mapRegionExists = null;
    server.Api.WorldManager.TestChunkExists(
        0, 0, 0, (bool exists) => chunkExists = exists);
    server.Api.WorldManager.TestMapChunkExists(
        0, 0, (bool exists) => mapChunkExists = exists);
    server.Api.WorldManager.TestMapRegionExists(
        0, 0, (bool exists) => mapRegionExists = exists);
    server.LoadChunksInline();

    Assert.IsTrue(chunkExists);
    Assert.IsTrue(mapChunkExists);
    Assert.IsTrue(mapRegionExists);
  }

  [TestMethod]
  public void FakeGameDbConnectionStoresAndDeletesPlayerData() {
    using FakeGameDbConnection db = new();

    Assert.IsNull(db.GetPlayerData("uid-1"));

    db.SetPlayerData("uid-1", [1, 2, 3]);
    Assert.AreSequenceEqual<byte>([1, 2, 3], db.GetPlayerData("uid-1"));

    // Matching SQLiteDbConnectionv2.SetPlayerData, null removes the entry.
    db.SetPlayerData("uid-1", null);
    Assert.IsNull(db.GetPlayerData("uid-1"));

    db.SetPlayerData("uid-2", [4, 5]);
    db.Dispose();
    Assert.IsNull(db.GetPlayerData("uid-2"));
  }
}
