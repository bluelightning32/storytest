using Delightful.StoryTest.Extensions;

using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Server;

namespace Delightful.StoryTest.Test;

[TestClass]
public class ServerSystemsTest {
  private static TextCommandResult ExecuteConsoleCommand(TestServer server,
                                                         string command) {
    TextCommandResult captured = null;
    Caller consoleCaller =
        new() { Type = EnumCallerType.Console, CallerRole = "admin",
                CallerPrivileges = ["*"], FromChatGroupId = 0 };
    server.Api.ChatCommands.ExecuteUnparsed(
        command, new TextCommandCallingArgs { Caller = consoleCaller },
        (TextCommandResult result) => captured = result);
    return captured;
  }

  [TestMethod]
  public void ServerSystemCommandsExecutesTimeAndSetBlock() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    TextCommandResult timeResult =
        ExecuteConsoleCommand(server, "/time set 14:00");
    Assert.IsNotNull(timeResult);
    Assert.AreEqual(EnumCommandStatus.Success, timeResult.Status,
                    timeResult.StatusMessage);
    Assert.AreEqual(14.0f, server.World.Calendar.HourOfDay, 0.1f);

    // Vintage Story's CmdSetBlock places the block and returns
    // TextCommandResult.Error("<block> + placed."), so verify the world state
    // and confirmation message directly. Prefixing coordinates with '='
    // selects absolute world coordinates instead of spawn-relative offsets.
    TextCommandResult setBlockResult =
        ExecuteConsoleCommand(server, "/setblock game:rock-granite =2 =3 =4");
    Assert.IsNotNull(setBlockResult);
    Assert.Contains("placed", setBlockResult.StatusMessage);
    Block placed = server.World.BlockAccessor.GetBlock(new BlockPos(2, 3, 4));
    Assert.AreEqual(new AssetLocation("game:rock-granite"), placed.Code);
  }

  [TestMethod]
  public void ServerSystemCalendarAdvancesTimeAndPersistsOnSave() {
    ServerOptions options = ServerOptions.EmptyWorld();
    using TestServer server = new(options);

    server.Server.Config.PassTimeWhenEmpty = true;
    long initialSeconds = server.Api.WorldManager.SaveGame.TotalGameSeconds;
    double initialHours = server.World.Calendar.TotalHours;
    server.World.Calendar.Add(6.0f);
    server.World.Calendar.SetTimeSpeedModifier("test-boost", 2.0f);
    server.World.Calendar.CalendarSpeedMul = 1.25f;
    server.StepTicks(5, 250);

    Assert.IsGreaterThan(initialHours, server.World.Calendar.TotalHours);
    Assert.IsGreaterThan(initialSeconds,
                         server.Api.WorldManager.SaveGame.TotalGameSeconds);

    // Before saving, FakeGameDbConnection still holds the startup SaveGame
    // snapshot rather than the updated calendar values.
    SaveGame beforeSave = server.Server.ChunkThread.GameDatabase.GetSaveGame();
    Assert.IsNotNull(beforeSave);
    Assert.AreEqual(initialSeconds, beforeSave.TotalGameSeconds);
    Assert.AreNotEqual(1.25f, beforeSave.CalendarSpeedMul);
    Assert.IsFalse(beforeSave.TimeSpeedModifiers.ContainsKey("test-boost"));

    long secondsAfterTick = server.Api.WorldManager.SaveGame.TotalGameSeconds;
    server.SaveGameInline();

    // Despite its "Get" name, GameDatabase.GetSaveGame() reads the raw byte[]
    // blob stored in FakeGameDbConnection (GetGameData()) and deserializes a
    // brand-new SaveGame instance on every call rather than returning the live
    // in-memory SaveGame reference. Reloading it here verifies that
    // ServerSystemCalendar.OnWorldBeingSaved flushed the calendar state and
    // SaveGameInline serialized it into the database.
    SaveGame reloaded = server.Server.ChunkThread.GameDatabase.GetSaveGame();
    Assert.IsNotNull(reloaded);
    Assert.AreNotSame(server.Api.WorldManager.SaveGame, reloaded);
    Assert.AreEqual(secondsAfterTick, reloaded.TotalGameSeconds);
    Assert.AreEqual(1.25f, reloaded.CalendarSpeedMul, 1e-6f);
    Assert.AreEqual(2.0f, reloaded.TimeSpeedModifiers["test-boost"], 1e-6f);
  }

  [TestMethod]
  public void ServerSystemBlockIdRemapperResolvesBlockMappings() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Assert.IsNotNull(granite);

    TextCommandResult result =
        ExecuteConsoleCommand(server, "/bir getid game:rock-granite");
    Assert.IsNotNull(result);
    Assert.AreEqual(EnumCommandStatus.Success, result.Status,
                    result.StatusMessage);
    Assert.Contains(granite.Id.ToString(), result.StatusMessage);
  }

  [TestMethod]
  public void ServerSystemMacrosCreatesListsAndDeletesMacros() {
    ServerOptions options = ServerOptions.EmptyWorld();
    using TestServer server = new(options);

    TextCommandResult addRes =
        ExecuteConsoleCommand(server, "/macro addcmd /time");
    Assert.AreEqual(EnumCommandStatus.Success, addRes.Status,
                    addRes.StatusMessage);

    TextCommandResult descRes =
        ExecuteConsoleCommand(server, "/macro desc Check server time");
    Assert.AreEqual(EnumCommandStatus.Success, descRes.Status,
                    descRes.StatusMessage);

    TextCommandResult privRes =
        ExecuteConsoleCommand(server, "/macro priv controlserver");
    Assert.AreEqual(EnumCommandStatus.Success, privRes.Status,
                    privRes.StatusMessage);

    TextCommandResult saveRes =
        ExecuteConsoleCommand(server, "/macro save checktime");
    Assert.AreEqual(EnumCommandStatus.Success, saveRes.Status,
                    saveRes.StatusMessage);

    TextCommandResult showRes =
        ExecuteConsoleCommand(server, "/macro show checktime");
    Assert.AreEqual(EnumCommandStatus.Success, showRes.Status,
                    showRes.StatusMessage);
    Assert.Contains("Check server time", showRes.StatusMessage);

    TextCommandResult listRes = ExecuteConsoleCommand(server, "/macro list");
    Assert.AreEqual(EnumCommandStatus.Success, listRes.Status,
                    listRes.StatusMessage);
    Assert.Contains("Check server time", listRes.StatusMessage);

    TextCommandResult delRes =
        ExecuteConsoleCommand(server, "/macro delete checktime");
    Assert.AreEqual(EnumCommandStatus.Success, delRes.Status,
                    delRes.StatusMessage);
  }

  [TestMethod]
  public void ServerSystemWorldAmbientUpdatesAndSavesAmbientData() {
    ServerOptions options = ServerOptions.EmptyWorld();
    using TestServer server = new(options);

    TextCommandResult res = ExecuteConsoleCommand(
        server, "/setambient {\"fogDensity\":{\"value\":0.05,\"weight\":1}}");
    Assert.AreEqual(EnumCommandStatus.Success, res.Status, res.StatusMessage);

    SaveGame beforeSave = server.Server.ChunkThread.GameDatabase.GetSaveGame();
    Assert.IsNotNull(beforeSave);
    Assert.IsNull(beforeSave.GetData("ambient"));

    server.SaveGameInline();
    // GameDatabase.GetSaveGame() deserializes a fresh SaveGame from the bytes
    // written to FakeGameDbConnection rather than returning the live instance.
    SaveGame reloaded = server.Server.ChunkThread.GameDatabase.GetSaveGame();
    Assert.IsNotNull(reloaded);
    Assert.AreNotSame(server.Api.WorldManager.SaveGame, reloaded);
    byte[] ambientData = reloaded.GetData("ambient");
    Assert.IsNotNull(ambientData);
    Assert.IsNotEmpty(ambientData);
  }

  [TestMethod]
  public void ServerSystemEntitySimulationAndPhysicsMoveSpawnedItemEntity() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    // Place a solid floor at y = 2 so the dropped item falls onto it.
    for (int x = 1; x <= 3; ++x) {
      for (int z = 1; z <= 3; ++z) {
        server.World.BlockAccessor.SetBlock(granite.Id, new BlockPos(x, 2, z));
      }
    }

    // Connect an online player nearby (outside item pickup range) so
    // PhysicsManager marks the dropped item as tracked and simulates gravity
    // on it, and verify hotbar inventory works.
    ServerPlayer observer = server.ConnectPlayer("observer", "uid-observer",
                                                 new Vec3d(8.5, 3.0, 2.5));
    IInventory hotbar = observer.InventoryManager.GetHotbarInventory();
    Assert.IsNotNull(hotbar);
    Assert.IsTrue(
        observer.InventoryManager.TryGiveItemstack(new ItemStack(granite, 2)));
    Assert.AreEqual(granite.Id, hotbar[0].Itemstack?.Block?.Id);

    Entity dropped = server.World.SpawnItemEntity(new ItemStack(granite),
                                                  new Vec3d(2.5, 6.0, 2.5));
    Assert.IsNotNull(dropped);
    double startY = dropped.Pos.Y;

    // Step server ticks so PhysicsManager and EntitySimulation run gravity.
    server.StepTicks(20, 50);

    Assert.IsTrue(
        server.Api.World.LoadedEntities.ContainsKey(dropped.EntityId));
    Assert.IsLessThan(
        startY, dropped.Pos.Y,
        $"Expected dropped entity to fall below {startY}, was {dropped.Pos.Y}.");
  }

  [TestMethod]
  public void ServerSystemUnloadChunksToggleCommandWorks() {
    ServerOptions options = ServerOptions.EmptyWorld();
    using TestServer server = new(options);

    TextCommandResult offRes =
        ExecuteConsoleCommand(server, "/chunk unload false");
    Assert.AreEqual(EnumCommandStatus.Success, offRes.Status,
                    offRes.StatusMessage);
    Assert.Contains("off", offRes.StatusMessage);

    TextCommandResult onRes =
        ExecuteConsoleCommand(server, "/chunk unload true");
    Assert.AreEqual(EnumCommandStatus.Success, onRes.Status,
                    onRes.StatusMessage);
    Assert.Contains("on", onRes.StatusMessage);
  }

  [TestMethod]
  public void CmdPlayerAndPlayerGroupsWorkWithFakePlayer() {
    ServerOptions options = ServerOptions.EmptyWorld();
    using TestServer server = new(options);

    ServerPlayer player =
        server.ConnectPlayer("alice", "uid-alice", new Vec3d(16.5, 4.0, 16.5));
    Assert.AreNotEqual("admin", player.Role.Code);
    TextCommandResult roleRes =
        ExecuteConsoleCommand(server, "/player alice role admin");
    Assert.AreEqual(EnumCommandStatus.Success, roleRes.Status,
                    roleRes.StatusMessage);
    Assert.AreEqual("admin", player.Role.Code);

    // Exercise ServerySystemPlayerGroups with the connected player as caller.
    TextCommandResult groupRes = null;
    server.Api.ChatCommands.Execute(
        "group",
        new TextCommandCallingArgs {
          Caller =
              new Caller { Type = EnumCallerType.Player, Player = player,
                           CallerPrivileges = player.Privileges,
                           CallerRole = player.Role.Code, FromChatGroupId = 0 },
          RawArgs = new CmdArgs("create builders"),
        },
        (TextCommandResult r) => groupRes = r);
    Assert.IsNotNull(groupRes);
    Assert.AreEqual(EnumCommandStatus.Success, groupRes.Status,
                    groupRes.StatusMessage);
    Assert.Contains((PlayerGroup g) => g.Name == "builders",
                    server.Server.PlayerDataManager.PlayerGroupsById.Values);
  }
}
