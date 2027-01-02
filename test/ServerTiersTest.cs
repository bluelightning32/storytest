using Delightful.StoryTest.Extensions;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Essentials;
using Vintagestory.GameContent;
using Vintagestory.Server;
using Vintagestory.ServerMods;

namespace Delightful.StoryTest.Test;

[TestClass]
public class ServerTiersTest {
  [TestMethod]
  public void AssetsOnlyTierBootsCleanlyWithZeroThreadsAndZeroErrors() {
    ServerOptions options = ServerOptions.AssetsOnly();
    options.AllowedBlockFiles = ["rock.json"];
    options.AllowedItemFiles = ["stone.json", "fruit.json"];

    using TestServer server = new(options);

    Assert.IsEmpty(server.Server.Serverthreads);
    Assert.IsEmpty(server.Server.ServerThreadLoops);
    Assert.IsEmpty(server.Logger.Errors,
                   "AssetsOnly logged errors:\n" +
                       string.Join("\n", server.Logger.Errors));

    // Verify ServerSystemBlockSimulation resolved block drops and called
    // OnLoadedNative, and ServerSystemCalendar initialized World.Calendar.
    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Assert.IsNotNull(granite);
    Assert.IsNotNull(granite.Drops);
    Assert.IsNotEmpty(granite.Drops);
    Assert.AreEqual(new AssetLocation("game:stone-granite"),
                    granite.Drops[0].ResolvedItemstack?.Collectible?.Code);
    Assert.IsNotNull(server.World.Calendar);
    Assert.IsGreaterThan(0, server.World.Calendar.DaysPerMonth);

    // Worldgen and background-thread ModSystems are excluded in Tier 1.
    Assert.IsNull(server.Api.ModLoader.GetModSystem<GenMaps>());
    Assert.IsNull(server.Api.ModLoader.GetModSystem<GenDeposits>());
    Assert.IsNull(server.Api.ModLoader.GetModSystem<PathfindingAsync>());
    Assert.IsNull(server.Api.ModLoader.GetModSystem<LeafBlockDecay>());
    Assert.IsNull(server.Api.ModLoader.GetModSystem<WorldMapManager>());
    Assert.IsNull(server.Api.ModLoader.GetModSystem<WeatherSystemServer>());

    // ServerSystemSupplyChunks is excluded in Tier 1, so worldgen startup
    // does not run and no spawn position or chunks are created.
    Assert.IsNull(server.Server.mapMiddleSpawnPos);
    Assert.IsNull(server.Api.WorldManager.SaveGame.DefaultSpawn);
    Assert.IsEmpty(server.Api.WorldManager.AllLoadedChunks);
  }

  [TestMethod]
  public void AssetsOnlyTierConnectPlayerCreatesInventoriesAndTicksCleanly() {
    ServerOptions options = ServerOptions.AssetsOnly();
    options.AllowedBlockFiles = ["rock.json"];
    options.AllowedItemFiles = ["stone.json"];

    using TestServer server = new(options);

    Assert.IsEmpty(server.Server.Serverthreads);
    Assert.IsEmpty(server.Server.ServerThreadLoops);
    Assert.IsFalse(server.SupportsConnectedClient());
    Assert.Contains(s => s.GetType().Name == "ServerSystemInventory",
                    server.Systems);

    // Filtered Tier 1 startup logs expected missing-asset warnings (such as
    // CharacterSystem's un-allowlisted clothes and rock/stone companion drops).
    // Snapshot the count so we can assert ConnectPlayer + StepTicks add none.
    int warningsBeforeJoin = server.Logger.Warnings.Count;
    ServerPlayer player =
        server.ConnectPlayer("tester", "uid-tester", new Vec3d(4.5, 2.0, 4.5));

    Assert.AreEqual(EnumClientState.Playing, player.ConnectionState);
    Assert.IsGreaterThanOrEqualTo(7, player.InventoryManager.Inventories.Count);
    Assert.IsNotNull(player.InventoryManager.GetOwnInventory("character"));
    Assert.IsNotNull(player.InventoryManager.GetHotbarInventory());
    Assert.IsNotNull(player.InventoryManager.GetOwnInventory("backpack"));

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Assert.IsTrue(
        player.InventoryManager.TryGiveItemstack(new ItemStack(granite, 2)));
    ItemSlot hotbarSlot0 = player.InventoryManager.GetHotbarInventory()[0];
    Assert.AreEqual(2, hotbarSlot0.StackSize);
    Assert.AreEqual(granite.Code, hotbarSlot0.Itemstack?.Collectible?.Code);

    // Exercises ServerSystemInventory tick listeners and verifies excluded
    // ServerUdpNetwork.physicsManager's tick listener was unregistered.
    server.StepTicks(5);

    Assert.IsEmpty(server.Logger.Errors,
                   "AssetsOnly ConnectPlayer logged errors:\n" +
                       string.Join("\n", server.Logger.Errors));
    Assert.IsEmpty(
        server.Logger.Warnings.Skip(warningsBeforeJoin),
        "AssetsOnly ConnectPlayer logged warnings:\n" +
            string.Join("\n", server.Logger.Warnings.Skip(warningsBeforeJoin)));

    server.DisconnectPlayer(player);
    Assert.AreEqual(EnumClientState.Offline, player.ConnectionState);
    Assert.IsNull(player.Client);

    // Reconnect at y == 0 to verify spawn clamping and repeat join handling.
    ServerPlayer reconnected =
        server.ConnectPlayer("tester", "uid-tester", new Vec3d(5.5, 0.0, 5.5));
    server.StepTicks(2);
    server.DisconnectPlayer(reconnected);

    Assert.IsEmpty(server.Logger.Errors,
                   "AssetsOnly reconnect logged errors:\n" +
                       string.Join("\n", server.Logger.Errors));
    // DisconnectPlayer logs an expected unloaded-chunk warning on Tier 1, so
    // check specifically that reconnect triggered no missing-inventory warning.
    Assert.DoesNotContain(
        w => w.Contains("character", StringComparison.OrdinalIgnoreCase) ||
             w.Contains("Failed to get", StringComparison.OrdinalIgnoreCase),
        server.Logger.Warnings.Skip(warningsBeforeJoin));
  }

  [TestMethod]
  public void EmptyWorldTierEnablesSafeSystemsWithZeroErrors() {
    ServerOptions options = ServerOptions.EmptyWorld();
    Assert.AreSequenceEqual(new ServerOptions().DenyModSystems,
                            options.DenyModSystems);
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    using TestServer server = new(options);

    Assert.DoesNotContain(s => s is ServerSystemUpnp, server.Systems);
    Assert.Contains(s => s is ServerSystemRelight, server.Systems);
    Assert.Contains(s => s is ServerSystemBlockSimulation, server.Systems);
    Assert.Contains(s => s is ServerSystemEntitySimulation, server.Systems);
    Assert.Contains(s => s is FakeServerSystemLoadConfig, server.Systems);
    Assert.Contains(t => t.Name == "Relight", server.Server.Serverthreads);
    Assert.IsEmpty(server.Logger.Errors,
                   "EmptyWorld logged errors:\n" +
                       string.Join("\n", server.Logger.Errors));
  }

  [TestMethod]
  public void SuperflatWorldUnfilteredTierBootsWithZeroErrorsAndSuperflat() {
    ServerOptions options = ServerOptions.SuperflatWorld(true);

    using TestServer server = new(options);

    // Verify full vanilla content, recipes, deposits, and localization loaded.
    // ServerConfig.ServerLanguage defaults to "en" independently of OS locale,
    // so the English translation assertion is stable across machines.
    Assert.IsGreaterThan(10000,
                         server.World.Blocks.Count(b => b?.Code != null));
    Assert.IsGreaterThan(4000, server.World.Items.Count(i => i?.Code != null));
    Assert.IsGreaterThan(500, server.World.EntityTypes.Count);
    Assert.IsGreaterThan(500, server.World.GridRecipes.Count);
    Assert.AreEqual("en", Lang.CurrentLocale);
    Assert.AreEqual("Granite rock", Lang.Get("block-rock-granite"));

    AssertSuperflatWorldSystemsAndTerrain(server, "SuperflatWorld(true)");
  }

  [TestMethod]
  public void SuperflatWorldFilteredTierGeneratesTerrainWithAllSubsystems() {
    ServerOptions options = ServerOptions.SuperflatWorld(false);

    using TestServer server = new(options);

    // Vanilla assets remain filtered; LoadLang is false (TestServer's
    // Lang.PreLoad already loads game/lang/en.json, while LoadLang reloads
    // mod/asset-manager lang files via Lang.Load).
    Assert.IsFalse(options.LoadLang);
    Assert.IsLessThan(1000, server.World.Blocks.Count(b => b?.Code != null));
    Assert.IsLessThan(1500, server.World.Items.Count(i => i?.Code != null));

    AssertSuperflatWorldSystemsAndTerrain(server, "SuperflatWorld(false)");
  }

  [TestMethod]
  public void StandardWorldTierGeneratesSeededTerrainAtOrAboveSeaLevel() {
    const int seed = 12345;
    const int expectedRainHeight = 119;
    using TestServer server = new(ServerOptions.StandardWorld(seed));

    Assert.IsEmpty(server.Logger.Errors,
                   "StandardWorld logged errors:\n" +
                       server.Logger.FormatCapturedLogs());
    Assert.IsEmpty(server.Logger.Warnings,
                   "StandardWorld logged warnings:\n" +
                       string.Join("\n", server.Logger.Warnings));
    Assert.AreEqual(seed, server.Server.SeedWorldgen);
    Assert.AreEqual("standard", server.Api.WorldManager.SaveGame.WorldType);
    Assert.IsGreaterThan(0, server.World.SeaLevel);

    BlockPos spawnPos = server.World.DefaultSpawnPosition.AsBlockPos;
    int chunkX = spawnPos.X / GlobalConstants.ChunkSize;
    int chunkZ = spawnPos.Z / GlobalConstants.ChunkSize;
    IMapChunk mapChunk = server.World.BlockAccessor.GetMapChunk(chunkX, chunkZ);
    Assert.IsNotNull(mapChunk);

    int localX = spawnPos.X % GlobalConstants.ChunkSize;
    int localZ = spawnPos.Z % GlobalConstants.ChunkSize;
    int rainHeight =
        mapChunk.RainHeightMap[(localZ * GlobalConstants.ChunkSize) + localX];
    Assert.IsGreaterThanOrEqualTo(server.World.SeaLevel, rainHeight);
    Assert.AreEqual(expectedRainHeight, rainHeight);
    Assert.AreEqual(rainHeight,
                    server.World.BlockAccessor.GetRainMapHeightAt(spawnPos));
  }

  private static void AssertSuperflatWorldSystemsAndTerrain(TestServer server,
                                                            string tierLabel) {
    Assert.IsEmpty(server.Logger.Errors,
                   $"{tierLabel} logged errors:\n" +
                       server.Logger.FormatCapturedLogs());
    Assert.IsEmpty(server.Logger.Warnings,
                   $"{tierLabel} logged warnings:\n" +
                       string.Join("\n", server.Logger.Warnings));

    // All 32 safe core ServerSystems plus 2 async ModSystem threads.
    Assert.HasCount(34, server.Systems);
    Assert.DoesNotContain(s => s is ServerSystemUpnp, server.Systems);

    // All 139 built-in ModSystems load (VSEssentials, VSSurvivalMod, and
    // VSCreativeMod).
    Assert.HasCount(139, server.Api.ModLoader.Systems);
    Assert.IsTrue(server.Api.ModLoader.IsModSystemEnabled(
        "Vintagestory.ServerMods.WorldEdit.WorldEdit"));
    Assert.IsTrue(server.Api.ModLoader.IsModSystemEnabled(
        "Vintagestory.ServerMods.GenBlockLayersFlat"));
    Assert.IsNotNull(server.Api.ModLoader.GetModSystem<GenTerra>());
    Assert.IsNotNull(server.Api.ModLoader.GetModSystem<GenMaps>());
    Assert.IsNotNull(server.Api.ModLoader.GetModSystem<GenBlockLayers>());
    Assert.IsNotNull(server.Api.ModLoader.GetModSystem<GenDeposits>());
    Assert.IsNotNull(server.Api.ModLoader.GetModSystem<GenDungeons>());
    Assert.IsNotNull(server.Api.ModLoader.GetModSystem<GenStoryStructures>());
    Assert.IsNotNull(server.Api.ModLoader.GetModSystem<WgenCommands>());
    Assert.IsNotNull(
        server.Api.ModLoader.GetModSystem<ModSystemDevastationEffects>());

    // Verify generated spawn terrain has claystone at y=0, bare dirt at y=1,
    // grass-covered soil at y=2, and air at y=3 across multiple positions.
    BlockPos spawnPos = server.World.DefaultSpawnPosition.AsBlockPos;
    AssertSuperflatLayersAt(server, spawnPos.X, spawnPos.Z);
    AssertSuperflatLayersAt(server, spawnPos.X + 7, spawnPos.Z - 4);

    // Chunk column (0, 0) is well outside the initial 7x7 spawn chunk patch;
    // confirm it is unloaded first so this proves post-spawn worldgen runs.
    server.SetChunkDBThreadPaused(true);
    Assert.IsNull(server.World.BlockAccessor.GetMapChunk(0, 0));
    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();
    AssertSuperflatLayersAt(server, 1, 1);
    AssertSuperflatLayersAt(server, 15, 20);

    server.StepTicks(10, 100);
    Assert.IsEmpty(server.Logger.Errors,
                   $"{tierLabel} ticks logged errors:\n" +
                       server.Logger.FormatCapturedLogs());
    Assert.IsEmpty(server.Logger.Warnings,
                   $"{tierLabel} ticks logged warnings:\n" +
                       string.Join("\n", server.Logger.Warnings));
  }

  private static void AssertSuperflatLayersAt(TestServer server, int x, int z) {
    Block layer0 = server.World.BlockAccessor.GetBlock(new BlockPos(x, 0, z));
    Block layer1 = server.World.BlockAccessor.GetBlock(new BlockPos(x, 1, z));
    Block layer2 = server.World.BlockAccessor.GetBlock(new BlockPos(x, 2, z));
    Block layer3 = server.World.BlockAccessor.GetBlock(new BlockPos(x, 3, z));

    Assert.AreEqual(new AssetLocation("game:rock-claystone"), layer0.Code);
    Assert.AreEqual(new AssetLocation("game:soil-medium-none"), layer1.Code);
    Assert.AreEqual(new AssetLocation("game:soil-medium-normal"), layer2.Code);
    Assert.AreEqual("normal", layer2.Variant["grasscoverage"]);
    Assert.AreEqual(EnumDrawType.TopSoil, layer2.DrawType);
    Assert.AreEqual(0, layer3.Id);

    IMapChunk mapChunk = server.World.BlockAccessor.GetMapChunk(
        x / GlobalConstants.ChunkSize, z / GlobalConstants.ChunkSize);
    Assert.IsNotNull(mapChunk);
    int localX = x % GlobalConstants.ChunkSize;
    int localZ = z % GlobalConstants.ChunkSize;
    Assert.AreEqual(
        2,
        mapChunk.RainHeightMap[(localZ * GlobalConstants.ChunkSize) + localX]);
    Assert.AreEqual(2, server.World.BlockAccessor.GetRainMapHeightAt(
                           new BlockPos(x, 0, z)));
  }
}
