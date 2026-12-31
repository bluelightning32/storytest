using Delightful.StoryTest;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ExampleMod.Tests;

// [TestClass] and [TestMethod] are MSTest attributes that tell the test runner
// which classes and methods to execute. StoryTest works with any .NET test
// framework, so you can replace these with xUnit ([Fact]) or NUnit
// ([TestFixture] / [Test]) equivalents.
[TestClass]
public class ExampleModTests {
  [TestMethod]
  public void ModJsonFilesAreValid() {
    // Tier 0 validates every *.json file in your mod's assets/ folder (plus
    // modinfo.json) without starting Vintage Story. It checks for valid JSON
    // syntax and rejects unexpected trailing text, while allowing Vintage
    // Story's // and /* */ comments. Block and item semantics are checked when
    // Vintage Story loads in Tier 1+.
    int validated = new ServerOptions().ValidateJsonFiles();
    Assert.IsGreaterThan(0, validated);
  }

  [TestMethod]
  public void LoadsModSystemAndCustomItem() {
    // Tier 1 (AssetsOnly) loads mod code and assets without chunks or
    // background server threads.
    ServerOptions options = ServerOptions.AssetsOnly();
    using TestServer server = new(options);

    // Retrieve the mod's ModSystem through the standard ICoreServerAPI.
    ExampleModSystem modSystem =
        server.Api.ModLoader.GetModSystem<ExampleModSystem>();
    Assert.IsNotNull(modSystem);
    Assert.IsTrue(modSystem.StartedOnServer);

    // Mod assets load automatically without being listed in ServerOptions.
    Item coin = server.World.GetItem(new AssetLocation("examplemod:luckycoin"));
    Assert.IsNotNull(coin);
    Assert.AreEqual(64, coin.MaxStackSize);
  }

  [TestMethod]
  public void PlacesVanillaBlockInInMemoryWorld() {
    // Tier 2 (EmptyWorld) enables chunks and world APIs; allowlist only the
    // vanilla JSON file needed by this test.
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);

    // StoryTest helper: pause Vintage Story's background chunk loader so chunk
    // I/O runs deterministically on this test thread.
    server.SetChunkDBThreadPaused(true);
    // Vintage Story API: queue chunk column (0, 0) for loading because block
    // (1, 1, 1) sits inside it (chunks are 32x32 blocks horizontally, and
    // blocks cannot be placed in unloaded chunks).
    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    // StoryTest helper: run the queued chunk load immediately on this thread.
    server.LoadChunksInline();

    ExampleModSystem modSystem =
        server.Api.ModLoader.GetModSystem<ExampleModSystem>();
    BlockPos pos = new(1, 1, 1);
    Block placed = modSystem.PlaceGranite(server.World, pos);

    Assert.AreEqual(new AssetLocation("game:rock-granite"), placed.Code);
  }
}
