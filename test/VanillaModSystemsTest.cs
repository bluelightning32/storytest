using Delightful.StoryTest.Extensions;

using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Essentials;
using Vintagestory.GameContent;
using Vintagestory.GameContent.Mechanics;
using Vintagestory.Server;

namespace Delightful.StoryTest.Test;

[TestClass]
public class VanillaModSystemsTest {
  private class SimplePoi(Vec3d pos, string type) : IPointOfInterest {
    public Vec3d Position { get; } = pos;
    public string Type { get; } = type;
  }
  [TestMethod]
  public void RoomRegistryDetectsEnclosedRoomAndOpening() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    // Build a hollow 3x3x3 granite cube centered at (10, 10, 10).
    for (int x = 9; x <= 11; ++x) {
      for (int y = 9; y <= 11; ++y) {
        for (int z = 9; z <= 11; ++z) {
          int blockId = (x == 10 && y == 10 && z == 10) ? 0 : granite.Id;
          server.World.BlockAccessor.SetBlock(blockId, new BlockPos(x, y, z));
        }
      }
    }

    RoomRegistry rooms = server.Api.ModLoader.GetModSystem<RoomRegistry>();
    Assert.IsNotNull(rooms);

    BlockPos interior = new(10, 10, 10);
    Room enclosed = rooms.GetRoomForPosition(interior);
    Assert.IsNotNull(enclosed);
    Assert.AreEqual(0, enclosed.ExitCount);
    Assert.IsTrue(enclosed.IsSmallRoom);

    // Punch a hole in one wall and re-query. RoomRegistry computes ExitCount
    // via a 3D BFS bounded by MAXROOMSIZE (14x14x14). Once the 1-block hole
    // lets the flood fill escape into open air, every face hitting that outer
    // bounding box increments ExitCount (resulting in hundreds of exits, not
    // 1).
    server.World.BlockAccessor.SetBlock(0, new BlockPos(11, 10, 10));
    Room opened = rooms.GetRoomForPosition(interior);
    Assert.IsNotNull(opened);
    Assert.IsGreaterThan(0, opened.ExitCount);
    Assert.IsFalse(opened.IsSmallRoom);
  }

  [TestMethod]
  public void PathfindSystemAndPathfindingAsyncFindPathOverFloor() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    // Clear above and lay a solid granite floor at y = 5 from x=2..12, z=2..6.
    for (int x = 2; x <= 12; ++x) {
      for (int z = 2; z <= 6; ++z) {
        server.World.BlockAccessor.SetBlock(granite.Id, new BlockPos(x, 5, z));
        for (int y = 6; y <= 8; ++y) {
          server.World.BlockAccessor.SetBlock(0, new BlockPos(x, y, z));
        }
      }
    }

    PathfindSystem pathfinder =
        server.Api.ModLoader.GetModSystem<PathfindSystem>();
    Assert.IsNotNull(pathfinder);

    // FindPathAsWaypoints parameters:
    // - start / end: floor BlockPos origin and destination.
    // - modeMinimumFleeDistance (-1): when <= 0, finds a path toward end; when
    //   > 0, finds an escape path that moves at least this distance away from
    //   end.
    // - maxFallHeight (1): max vertical drop in blocks allowed per step.
    // - stepHeight (1.01f): max vertical climb height (slightly above 1 so a
    //   full-block step-up passes float comparison).
    // - entityCollBox: entity bounding box checked for block clearance.
    // - searchDepth (1000): max A* nodes explored before giving up.
    // - mhdistanceTolerance (1): when > 0, the path does not have to land on
    //   end exactly; A* stops once it reaches a block within this many blocks
    //   of end along each axis (X, Y, and Z). Passing 0 requires reaching end
    //   exactly.
    Cuboidf box = new(-0.3f, 0, -0.3f, 0.3f, 1.5f, 0.3f);
    List<Vec3d> waypoints = pathfinder.FindPathAsWaypoints(
        start: new BlockPos(3, 6, 4), end: new BlockPos(10, 6, 4),
        modeMinimumFleeDistance: -1, maxFallHeight: 1, stepHeight: 1.01f,
        entityCollBox: box, searchDepth: 1000, mhdistanceTolerance: 1);
    Assert.IsNotNull(waypoints);
    Assert.IsNotEmpty(waypoints);

    // Also exercise PathfindingAsync's dedicated ai-pathfinding worker thread.
    PathfindingAsync asyncPathfinder =
        server.Api.ModLoader.GetModSystem<PathfindingAsync>();
    Assert.IsNotNull(asyncPathfinder);
    PathfinderTask task =
        new(startBlockPos: new BlockPos(3, 6, 4),
            targetBlockPos: new BlockPos(10, 6, 4), modeMinFleeDistance: -1,
            maxFallHeight: 1, stepHeight: 1.01f, collisionBox: box,
            searchDepth: 1000, mhdistanceTolerance: 1,
            creatureType: EnumAICreatureType.Default);
    asyncPathfinder.EnqueuePathfinderTask(task);
    Assert.IsTrue(server.RunMainTasksUntil(5000, () => task.Finished));
    Assert.IsNotNull(task.waypoints);
    Assert.IsNotEmpty(task.waypoints);
  }

  [TestMethod]
  public void PoiRegistryStoresAndQueriesPointsOfInterest() {
    ServerOptions options = ServerOptions.EmptyWorld();
    using TestServer server = new(options);

    POIRegistry poiRegistry = server.Api.ModLoader.GetModSystem<POIRegistry>();
    Assert.IsNotNull(poiRegistry);

    SimplePoi poi = new(new Vec3d(16.5, 5.0, 16.5), "testbeacon");
    poiRegistry.AddPOI(poi);

    IPointOfInterest found = poiRegistry.GetNearestPoi(
        new Vec3d(18.0, 5.0, 16.5), 10.0f,
        (IPointOfInterest p) => p.Type == "testbeacon");
    Assert.AreSame(poi, found);
  }

  [TestMethod]
  public void BlockReinforcementAddsAndConsumesStrength() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    BlockPos pos = new(4, 4, 4);
    server.World.BlockAccessor.SetBlock(granite.Id, pos);

    ModSystemBlockReinforcement reinforcement =
        server.Api.ModLoader.GetModSystem<ModSystemBlockReinforcement>();
    Assert.IsNotNull(reinforcement);

    ServerPlayer player = server.GetOrAddPlayer("builder", "uid-builder");
    Assert.IsTrue(reinforcement.StrengthenBlock(pos, player, 10));
    Assert.IsTrue(reinforcement.IsReinforced(pos));
    Assert.AreEqual(10, reinforcement.GetReinforcment(pos).Strength);

    reinforcement.ConsumeStrength(pos, 3);
    Assert.AreEqual(7, reinforcement.GetReinforcment(pos).Strength);
  }

  [TestMethod]
  public void Tier2ModSystemsLoadedAndTickCleanly() {
    ServerOptions options = ServerOptions.EmptyWorld();
    // Allowlist snowlayer.json so WeatherSystemServer's config/weather.json
    // resolves game:snowlayer-1..3 without logging startup errors.
    options.AllowedBlockFiles = ["snowlayer.json"];
    using TestServer server = new(options);

    // Check all 8 Tier 2-added runtime/background ModSystems (denied in Tier 1
    // AssetsOnly) plus the three systems historically disabled in early
    // StoryTest versions.
    Type[] expectedModSystems = [
      typeof(PathfindingAsync),
      typeof(LeafBlockDecay),
      typeof(WorldMapManager),
      typeof(ModSystemOreMap),
      typeof(ModSystemEntityOwnership),
      typeof(WeatherSystemServer),
      typeof(WeatherSystemCommands),
      typeof(ModSystemFireFromLightning),
      typeof(ModSystemItemRendererOptimizer),
      typeof(MechanicalPowerMod),
      typeof(ClothManager),
    ];
    foreach (Type modSystemType in expectedModSystems) {
      Assert.IsNotNull(
          server.Api.ModLoader.GetModSystem(modSystemType.FullName),
          $"Expected Tier 2 ModSystem {modSystemType.FullName} to be loaded.");
    }

    // Step enough ticks to trigger MechanicalPowerMod (20 ms),
    // ModSystemItemRendererOptimizer (1001 ms), and WeatherSystemServer (200
    // ms).
    server.StepTicks(15, 100);
    Assert.IsFalse(server.Server.DidExit());
    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected errors during Tier 2 ModSystem tick:\n" +
                       server.Logger.FormatCapturedLogs());
  }

  [TestMethod]
  public void CharacterSystemAndColorMapsAndCookingRecipesLoad() {
    ServerOptions options = ServerOptions.AssetsOnly();
    options.AllowedItemFiles =
        ["fruit.json", "egg.json", "vegetable.json", "poultry.json"];
    options.AllowedBlockFiles = ["bowl-meal.json"];
    options.OtherAllowedAssetFiles[AssetCategory.recipes] =
        ["vegetablestew.json"];
    using TestServer server = new(options);

    CharacterSystem chars =
        server.Api.ModLoader.GetModSystem<CharacterSystem>();
    Assert.IsNotNull(chars);
    Assert.IsNotEmpty(chars.characterClasses);
    Assert.IsNotEmpty(chars.traits);

    SurvivalCoreSystem survival =
        server.Api.ModLoader.GetModSystem<SurvivalCoreSystem>();
    Assert.IsNotNull(survival);
    Assert.IsNotEmpty(survival.metalsByCode);
    Assert.IsTrue(survival.metalsByCode.ContainsKey("copper"));

    RecipeRegistrySystem recipes =
        server.Api.ModLoader.GetModSystem<RecipeRegistrySystem>();
    Assert.IsNotNull(recipes);
    Assert.Contains(r => r.Code == "vegetablestew", recipes.CookingRecipes);
  }

  [TestMethod]
  public void WeatherSystemServerLoadsPatternsAndTicksCleanly() {
    ServerOptions options = ServerOptions.EmptyWorld();
    using TestServer server = new(options);

    WeatherSystemServer weather =
        server.Api.ModLoader.GetModSystem<WeatherSystemServer>();
    Assert.IsNotNull(weather);
    Assert.IsNotEmpty(weather.WeatherConfigs);
    Assert.IsNotEmpty(weather.WindConfigs);

    server.StepTicks(5, 200);
    PrecipitationState precip =
        weather.GetPrecipitationState(new Vec3d(10, 100, 10));
    Assert.IsNotNull(precip);
  }

  [TestMethod]
  public void EntityPartitioningAndWorldMapManagerWorkInWorldTier() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Entity dropped = server.World.SpawnItemEntity(new ItemStack(granite),
                                                  new Vec3d(10.5, 5.0, 10.5));
    server.StepTicks(2, 50);

    EntityPartitioning partitioning =
        server.Api.ModLoader.GetModSystem<EntityPartitioning>();
    Assert.IsNotNull(partitioning);
    Entity nearest = partitioning.GetNearestEntity(
        new Vec3d(11.0, 5.0, 10.5), 5.0, (Entity e) => e is EntityItem,
        EnumEntitySearchType.Inanimate);
    Assert.AreSame(dropped, nearest);

    WorldMapManager mapManager =
        server.Api.ModLoader.GetModSystem<WorldMapManager>();
    Assert.IsNotNull(mapManager);
    Assert.Contains((MapLayer l) => l is WaypointMapLayer,
                    mapManager.MapLayers);
  }

  [TestMethod]
  public void WolfCatchesAndKillsHareInFencedPen() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles =
        ["rock.json", "fence-free.json", "snowlayer.json"];
    options.OtherAllowedAssetFiles[AssetCategory.entities] =
        ["wolf-adult.json", "hare-adult.json"];
    options.OtherAllowedAssetFiles[AssetCategory.shapes] =
        ["eurasian-adult.json", "european-male.json", "european-female.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    // A new Vintage Story server starts at 08:00
    // (SaveGame.GetTotalGameSecondsStart() = 28,800 s + 4 months). In
    // wolf-adult.json, the wolf's Sleep task runs during 01:00-03:00 and
    // 10:00-18:00 with priorityForCancel 1.55, which exceeds its hare-hunting
    // seekentity priority (1.5), so once asleep the wolf will not wake up to
    // hunt. Starting at 08:00 leaves only 2 in-game hours before the 10:00
    // sleep window; advance the calendar to 04:00 (just after 01:00-03:00) for
    // a full 6 in-game hours of awake hunting time.
    server.Server.GameWorldCalendar.SetDayTime(4f);
    Assert.AreEqual(4f, server.World.Calendar.HourOfDay, 0.01f);

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    // Place the unoriented "empty" fence variant and let
    // BlockFence.OnNeighbourBlockChange auto-orient sides and corners.
    Block fence = server.World.GetBlock(
        new AssetLocation("game:woodenfence-oak-empty-free"));
    Assert.IsNotNull(fence);

    // Arena layout (top-down at y=3..4; granite floor at y=2 covers x=9..16,
    // z=9..16):
    //
    //     x: 9 10 11 12 13 14 15 16       20
    // z=9 :  .  .  .  .  .  .  .  .
    // z=10:  .  #  #  #  #  #  #  .
    // z=11:  .  #  _  _  _  _  #  .
    // z=12:  .  #  W  _  _  H  #  .        O
    // z=13:  .  #  _  _  _  _  #  .
    // z=14:  .  #  _  _  _  _  #  .
    // z=15:  .  #  #  #  #  #  #  .
    // z=16:  .  .  .  .  .  .  .  .
    //
    // Vertical cross-section along z=12:
    //   y=4:    #              #
    //   y=3:    #  W        H  #           O
    //   y=2: G  G  G  G  G  G  G  G
    //
    // Legend:
    //   # = 2-high oak fence (y=3..4)      _ = open air (4x4 interior)
    //   . = exposed granite floor (y=2)    G = granite floor block (y=2)
    //   W = wolf at (11.5, 3, 12.5)        H = hare at (14.2, 3, 12.5)
    //   O = Creative-mode observer outside the pen at (20.5, 3, 12.5)
    const int minWall = 10;
    const int maxWall = 15;
    for (int x = minWall - 1; x <= maxWall + 1; ++x) {
      for (int z = minWall - 1; z <= maxWall + 1; ++z) {
        server.World.BlockAccessor.SetBlock(granite.Id, new BlockPos(x, 2, z));
        for (int y = 3; y <= 6; ++y) {
          server.World.BlockAccessor.SetBlock(0, new BlockPos(x, y, z));
        }
      }
    }

    // Build a 2-block-tall wooden fence perimeter enclosing a 4x4 pen
    // (x=11..14, z=11..14) so the faster hare cannot outrun the wolf.
    // BlockAccessor.SetBlock is a low-level write that skips neighbor
    // notifications (unlike player placement or BreakBlock), so call
    // TriggerNeighbourBlockUpdate explicitly to enqueue each position on
    // ServerMain.UpdatedBlocks.
    for (int y = 3; y <= 4; ++y) {
      for (int x = minWall; x <= maxWall; ++x) {
        for (int z = minWall; z <= maxWall; ++z) {
          if (x == minWall || x == maxWall || z == minWall || z == maxWall) {
            BlockPos pos = new(x, y, z);
            server.World.BlockAccessor.SetBlock(fence.Id, pos);
            server.World.BlockAccessor.TriggerNeighbourBlockUpdate(pos);
          }
        }
      }
    }
    // ServerSystemBlockSimulation.UpdateEvery100ms is registered with a 100 ms
    // interval checked via strict `>` (elapsed - lastUpdate > 100), so a single
    // 101 ms step fires the listener and drains all queued updates (up to 500
    // per tick, including cascading fence orientation updates) at once.
    server.StepTicks(1, 101);
    Assert.AreEqual(
        new AssetLocation("game:woodenfence-oak-es-free"),
        server.World.BlockAccessor.GetBlock(new BlockPos(minWall, 3, minWall))
            .Code);
    Assert.AreEqual(new AssetLocation("game:woodenfence-oak-ew-free"),
                    server.World.BlockAccessor
                        .GetBlock(new BlockPos(minWall + 1, 3, minWall))
                        .Code);

    // Connect a Creative-mode observer outside the pen so PhysicsManager marks
    // both animals as tracked without the wolf targeting the player.
    ServerPlayer observer = server.ConnectPlayer("observer", "uid-observer",
                                                 new Vec3d(20.5, 3.0, 12.5));
    observer.WorldData.CurrentGameMode = EnumGameMode.Creative;

    EntityProperties wolfProps = server.World.GetEntityType(
        new AssetLocation("game:wolf-eurasian-adult-male"));
    EntityProperties hareProps = server.World.GetEntityType(
        new AssetLocation("game:hare-european-adult-male"));
    Assert.IsNotNull(wolfProps);
    Assert.IsNotNull(hareProps);

    Entity wolf = server.World.ClassRegistry.CreateEntity(wolfProps);
    wolf.Pos.SetPos(11.5, 3.0, 12.5);
    server.World.SpawnEntity(wolf);

    Entity hare = server.World.ClassRegistry.CreateEntity(hareProps);
    hare.Pos.SetPos(14.2, 3.0, 12.5);
    server.World.SpawnEntity(hare);

    // Ensure the wolf is hungry (not in the "saturated" emotion state) so
    // AiTaskSeekEntity is immediately eligible to hunt the hare.
    EntityBehaviorEmotionStates wolfEmotions =
        wolf.GetBehavior<EntityBehaviorEmotionStates>();
    Assert.IsNotNull(wolfEmotions);
    wolfEmotions.ClearStates();
    wolf.WatchedAttributes.SetDouble("lastMealEatenTotalHours", -9999);

    PathfindingAsync asyncPathfinder =
        server.Api.ModLoader.GetModSystem<PathfindingAsync>();
    Assert.IsNotNull(asyncPathfinder);

    Assert.IsTrue(hare.Alive);
    // PhysicsManager accumulates dt into physicsTickAccum and executes fixed
    // 1/30 s (~33.3 ms) physics substeps. If physicsTickAccum exceeds 0.4 s
    // (400 ms), PhysicsManager assumes a server stall and discards the excess
    // via `physicsTickAccum %= 0.4f`, dropping movement substeps. Stepping by
    // 100 ms stays well below the 400 ms discard threshold (running 3 clean
    // physics substeps per call), exceeds the 20 ms AI/behavior update interval
    // while staying fine-grained enough for steering and melee attacks inside a
    // 4x4 pen, and uses ~3x fewer main-loop iterations than 33 ms steps so the
    // hunt finishes in under half a second of wall time.
    for (int i = 0; i < 2400 && hare.Alive; ++i) {
      server.StepTicks(1, 100);
      if (!asyncPathfinder.PathfinderTasks.IsEmpty) {
        server.RunMainTasksUntil(50,
                                 () => asyncPathfinder.PathfinderTasks.IsEmpty);
      }
    }

    Assert.IsFalse(
        hare.Alive,
        $"Expected wolf at {wolf.Pos.XYZ} to catch and kill hare at {hare.Pos.XYZ}. " +
            $"ElapsedMs={server.Server.ElapsedMilliseconds}, " +
            $"WolfState={wolf.State}, HareState={hare.State}");
    Assert.IsTrue(wolf.Alive);
    Assert.IsTrue(wolfEmotions.IsInEmotionState("saturated"));
    Assert.IsEmpty(server.Logger.Errors,
                   "Wolf/hare test logged errors:\n" +
                       server.Logger.FormatCapturedLogs());
  }
}
