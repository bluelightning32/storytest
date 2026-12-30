using Delightful.StoryTest.Extensions;

using Vintagestory.API.Common;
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
  public void WithWorldTierEnablesSafeSystemsWithZeroErrors() {
    ServerOptions options = ServerOptions.WithWorld();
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
                   "WithWorld logged errors:\n" +
                       string.Join("\n", server.Logger.Errors));
  }
}
