using System.Diagnostics;

using Delightful.StoryTest.Extensions;

using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Client;
using Vintagestory.Common;
using Vintagestory.Server;

namespace Delightful.StoryTest.Test;

[TestClass]
public class TestServerTest {
  [TestMethod]
  public void RepeatedServerCreationDoesNotLeakThreads() {
    // Warm up .NET thread pool and Vintage Story statics first.
    using (TestServer warmup = new()) {}
    int baselineThreads = Process.GetCurrentProcess().Threads.Count;

    for (int i = 0; i < 5; ++i) {
      using TestServer server = new();
      Assert.IsNotNull(server.World);
    }

    int finalThreads = Process.GetCurrentProcess().Threads.Count;
    // Previously each TestServer leaked ~9 threads (~45 across 5 iterations).
    // Allow small slack for .NET ThreadPool workers.
    Assert.IsLessThanOrEqualTo(
        baselineThreads + 8, finalThreads,
        $"Thread count grew from {baselineThreads} to {finalThreads} across 5 server launches.");
  }

  [TestMethod]
  public void DisposingOneServerDoesNotStopAnotherConcurrentServersThreads() {
    using TestServer first = new();
    using TestServer second = new();

    Assert.IsNotEmpty(first.Server.Serverthreads);
    Assert.IsNotEmpty(second.Server.Serverthreads);
    Assert.IsTrue(second.Server.Serverthreads.All(t => t.IsAlive));

    first.Dispose();
    // Give second's 1 ms ServerThread loops time to notice any global stop
    // flag if one had been mutated.
    Thread.Sleep(25);

    Assert.IsTrue(first.Server.Serverthreads.All(t => !t.IsAlive));
    Assert.IsTrue(second.Server.Serverthreads.All(t => t.IsAlive));

    second.Dispose();
    Assert.IsTrue(second.Server.Serverthreads.All(t => !t.IsAlive));
  }

  [TestMethod]
  public void
  StepTicksAdvancesElapsedMillisecondsFiresListenersAndDrainsMainTasks() {
    using TestServer server = new();
    Assert.IsFalse(server.Server.totalUnpausedTime.IsRunning);
    long startMs = server.Server.ElapsedMilliseconds;
    int tickCount = 0;
    bool delayedRan = false;
    bool mainTaskRan = false;

    // EventManager checks strict '>' (elapsedMs - last > interval), so a 90 ms
    // interval fires on every 100 ms step.
    server.Api.Event.RegisterGameTickListener((float _) => tickCount++, 90);
    server.Api.Event.RegisterCallback((float _) => delayedRan = true, 250);
    server.Api.Event.EnqueueMainThreadTask(() => mainTaskRan = true,
                                           "stepticks-test");

    server.StepTicks(2, 100);
    Assert.AreEqual(2, tickCount);
    Assert.IsTrue(mainTaskRan);
    Assert.IsFalse(delayedRan);
    Assert.AreEqual(200, server.Server.ElapsedMilliseconds - startMs);

    server.StepTicks(1, 100);
    Assert.AreEqual(3, tickCount);
    Assert.IsTrue(delayedRan);
    Assert.AreEqual(300, server.Server.ElapsedMilliseconds - startMs);

    // Default overload advances 50 ms per tick (2 ticks = 100 ms > 90 ms).
    long beforeDefaultStep = server.Server.ElapsedMilliseconds;
    server.StepTicks(2);
    Assert.AreEqual(100, server.Server.ElapsedMilliseconds - beforeDefaultStep);
    Assert.AreEqual(4, tickCount);

    Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                                                          server.StepTicks(-1));
    Assert.ThrowsExactly<ArgumentOutOfRangeException>(
        () => server.StepTicks(1, -1));
  }

  [TestMethod]
  public void
  DefaultServerEnablesSafeCoreSystemsAndStripsDeniedRelightThread() {
    ServerOptions options = new() { AllowedBlockFiles = ["rock.json"],
                                    AllowedItemFiles = ["stone.json"] };
    using (TestServer server = new(options)) {
      Assert.DoesNotContain(s => s is ServerSystemUpnp, server.Systems);
      Assert.Contains(s => s is ServerSystemRelight, server.Systems);
      Assert.Contains(s => s is ServerSystemBlockSimulation, server.Systems);
      Assert.Contains(s => s is ServerSystemEntitySimulation, server.Systems);
      Assert.Contains(s => s is FakeServerSystemLoadConfig, server.Systems);
      Assert.Contains(t => t.Name == "Relight", server.Server.Serverthreads);

      // Verify ServerSystemBlockSimulation resolved block drops and
      // ServerSystemCalendar initialized World.Calendar.
      Block granite =
          server.World.GetBlock(new AssetLocation("game:rock-granite"));
      Assert.IsNotNull(granite);
      Assert.IsNotNull(granite.Drops);
      Assert.IsNotEmpty(granite.Drops);
      Assert.AreEqual(new AssetLocation("game:stone-granite"),
                      granite.Drops[0].ResolvedItemstack?.Collectible?.Code);
      Assert.IsNotNull(server.World.Calendar);
      Assert.IsGreaterThan(0, server.World.Calendar.DaysPerMonth);
    }

    ServerOptions withoutRelight = new() { AllowedBlockFiles = ["rock.json"] };
    withoutRelight.DenySystems.Add(typeof(ServerSystemRelight));
    using (TestServer server = new(withoutRelight)) {
      Assert.DoesNotContain(s => s is ServerSystemRelight, server.Systems);
      Assert.DoesNotContain(t => t.Name == "Relight",
                            server.Server.Serverthreads);
    }
  }

  [TestMethod]
  public void
  ConnectPlayerSpawnsEntityMarksPlayingAndUpdatesPositionOnRepeatCall() {
    ServerOptions options = ServerOptions.EmptyWorld();
    using TestServer server = new(options);
    Vec3d startPos = new(4.5, 2.0, 4.5);
    Vec3d movedPos = new(6.5, 2.0, 4.5);

    ServerPlayer player =
        server.ConnectPlayer("tester", "uid-tester", startPos);

    Assert.AreEqual(EnumClientState.Playing, player.ConnectionState);
    Assert.AreEqual("uid-tester",
                    player.Entity.WatchedAttributes.GetString("playerUID"));
    Assert.AreEqual(startPos.X, player.Entity.Pos.X, 1e-6);
    Assert.AreEqual(startPos.Y, player.Entity.Pos.Y, 1e-6);
    Assert.AreEqual(startPos.Z, player.Entity.Pos.Z, 1e-6);
    Assert.IsNotNull(server.World.GetEntityById(player.Entity.EntityId));
    Assert.AreSame(player, server.World.PlayerByUid("uid-tester"));
    Assert.IsTrue(server.Server.Clients.ContainsKey(player.ClientId));

    ConnectedClient client = server.Server.Clients[player.ClientId];
    Assert.IsFalse(client.IsSinglePlayerClient);
    server.Server.PlayerDataManager.GetOrCreateServerPlayerData("uid-tester",
                                                                "tester");
    Assert.AreNotEqual("admin", player.Role.Code);

    ServerPlayer reconnected =
        server.ConnectPlayer("tester", "uid-tester", movedPos);
    Assert.AreSame(player, reconnected);
    Assert.AreEqual(movedPos.X, player.Entity.Pos.X, 1e-6);
    Assert.AreEqual(movedPos.Y, player.Entity.Pos.Y, 1e-6);
    Assert.AreEqual(movedPos.Z, player.Entity.Pos.Z, 1e-6);
  }

  [TestMethod]
  public void
  MockNetConnectionAutoRepliesToServerPingsAndAvoidsTimeoutDisconnect() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);
    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    // Configure a 1-second ping timeout before connecting players so
    // ServerSystemNotifyPing disconnects unresponsive clients quickly.
    server.Server.Config.ClientConnectionTimeout = 1;

    // Override ServerSystemNotifyPing's 1-second wall-clock Timer (which reads
    // DateTime.UtcNow) so pings fire every 1 ms instead of waiting seconds in
    // wall-clock time. Cap MaxDeltaTime to 1 ms too so each tick invokes
    // PingTimerTick at most once.
    Vintagestory.Server.Timer pingTimer =
        server.GetServerSystem<ServerSystemNotifyPing>().PingTimer;
    pingTimer.Interval = 0.001;
    pingTimer.MaxDeltaTime = 0.001;

    int healthyPingsReceived = 0;
    bool pingSentToPacketReceived = false;
    MockNetConnection healthyConn = new();
    // Chain onto the default PingPacketReceived auto-reply handler to confirm
    // real ServerSystemNotifyPing pings arrive there rather than
    // PacketReceived.
    healthyConn.PingPacketReceived +=
        _ => healthyPingsReceived++;
    healthyConn.PacketReceived += packet => {
      if (packet.Id == Packet_ServerIdEnum.Ping) {
        pingSentToPacketReceived = true;
      }
    };
    ServerPlayer healthy = server.ConnectPlayer(
        "healthy", "uid-healthy", new Vec3d(4.5, 2.0, 4.5), healthyConn);

    // Clear PingPacketReceived on a control player to simulate a client that
    // stops replying to pings.
    MockNetConnection silentConn = new() { PingPacketReceived = null };
    ServerPlayer silent = server.ConnectPlayer(
        "silent", "uid-silent", new Vec3d(6.5, 2.0, 4.5), silentConn);

    // ServerSystemNotifyPing paces PingTimerTick with its wall-clock Timer
    // (overridden to 1 ms above) and compares client ping age against
    // Server.totalUnpausedTime. Step simulated ticks until
    // ServerSystemNotifyPing kicks the silent player.
    Stopwatch wallClock = Stopwatch.StartNew();
    while (silent.ConnectionState != EnumClientState.Offline &&
           wallClock.Elapsed < TimeSpan.FromSeconds(5)) {
      server.StepTicks(1, 250);
      Thread.Sleep(2);
    }

    Assert.AreEqual(
        EnumClientState.Offline, silent.ConnectionState,
        "Expected ServerSystemNotifyPing to disconnect the silent client.");
    Assert.IsFalse(server.Server.Clients.ContainsKey(silent.ClientId));
    Assert.AreEqual(EnumClientState.Playing, healthy.ConnectionState);
    Assert.IsTrue(server.Server.Clients.ContainsKey(healthy.ClientId));
    Assert.IsGreaterThanOrEqualTo(2, healthyPingsReceived);
    Assert.IsFalse(pingSentToPacketReceived);
    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected errors:\n" + server.Logger.FormatCapturedLogs());
  }

  [TestMethod]
  public void ConnectDisconnectAndReconnectTriggerJoinAndLeaveEvents() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);
    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    List<string> events = [];
    // Fires only on a player's very first join (when new player data is
    // created).
    server.Api.Event.PlayerCreate += p => events.Add($"Create:{p.PlayerUID}");
    // Fires on every join (new or returning) while the client is still loading.
    server.Api.Event.PlayerJoin += p => events.Add($"Join:{p.PlayerUID}");
    // Fires after PlayerJoin once the client finishes loading and enters the
    // playing state.
    server.Api.Event.PlayerNowPlaying += p =>
        events.Add($"NowPlaying:{p.PlayerUID}");
    // Fires only when a player intentionally leaves the server (not on kicks or
    // timeouts).
    server.Api.Event.PlayerLeave += p => events.Add($"Leave:{p.PlayerUID}");
    // Fires whenever a player disconnects for any reason (leave, kick, or
    // timeout).
    server.Api.Event.PlayerDisconnect += p =>
        events.Add($"Disconnect:{p.PlayerUID}");

    ServerPlayer first =
        server.ConnectPlayer("tester", "uid-tester", new Vec3d(4.5, 2.0, 4.5));
    int firstClientId = first.ClientId;
    long firstEntityId = first.Entity.EntityId;
    Assert.AreEqual(EnumClientState.Playing, first.ConnectionState);
    Assert.AreSequenceEqual(
        ["Join:uid-tester", "Create:uid-tester", "NowPlaying:uid-tester"],
        events);
    events.Clear();

    server.DisconnectPlayer(first);
    Assert.AreEqual(EnumClientState.Offline, first.ConnectionState);
    Assert.IsFalse(server.Server.Clients.ContainsKey(firstClientId));
    Assert.IsNull(server.World.GetEntityById(firstEntityId));
    Assert.AreSequenceEqual(["Leave:uid-tester", "Disconnect:uid-tester"],
                            events);
    events.Clear();

    ServerPlayer second =
        server.ConnectPlayer("tester", "uid-tester", new Vec3d(6.5, 2.0, 4.5));
    Assert.AreEqual(EnumClientState.Playing, second.ConnectionState);
    Assert.AreEqual(6.5, second.Entity.Pos.X, 1e-6);
    Assert.IsNotNull(server.World.GetEntityById(second.Entity.EntityId));
    Assert.AreSame(second, server.World.PlayerByUid("uid-tester"));
    Assert.AreSequenceEqual(["Join:uid-tester", "NowPlaying:uid-tester"],
                            events);
    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected errors:\n" + server.Logger.FormatCapturedLogs());
  }

  [TestMethod]
  public void
  MockNetConnectionReceivesServerPacketsAndRepliesToPlaceGraniteOnLogPlatform() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["log.json", "rock.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Assert.IsNotNull(granite);

    // Step 1: Build a 2-log platform.
    BlockPos standLogPos = new(4, 1, 4);
    BlockPos targetLogPos = new(5, 1, 4);
    BlockPos placePos = new(5, 2, 4);
    Block oakLog = server.FillBlocks(new Cuboidi(4, 1, 4, 6, 2, 5),
                                     "game:log-placed-oak-ud");

    // Listen for the server's inventory update confirming the player received
    // the granite block, then reply with a block-placement packet targeting the
    // other log block.
    bool sentPlacePacket = false;
    MockNetConnection connection = null;
    connection = new MockNetConnection((Packet_Server packet) => {
      if (sentPlacePacket || packet.Id != Packet_ServerIdEnum.InventoryUpdate ||
          packet.InventoryUpdate?.ItemStack?.ItemId != granite.Id) {
        return;
      }

      sentPlacePacket = true;
      BlockSelection placeSelection = new() {
        Position = placePos,
        Face = BlockFacing.UP,
        HitPosition = new Vec3d(0.5, 1.0, 0.5),
        DidOffset = true,
      };
      // Step 4: Reply with client-to-server block placement packet.
      connection.SendToServer(
          ClientPackets.BlockInteraction(placeSelection, 1, 0));
    });

    // Step 2: Connect the player standing on the first log block.
    ServerPlayer player = server.ConnectPlayer(
        "builder", "uid-builder", new Vec3d(4.5, 2.0, 4.5), connection);

    // Step 3: Give the player a granite stone block.
    Assert.IsTrue(
        player.InventoryManager.TryGiveItemstack(new ItemStack(granite)));

    // Run ticks so ServerSystemInventory sends InventoryUpdate, the callback
    // replies with BlockInteraction, and ServerSystemBlockSimulation processes
    // it through ServerMain.PacketParsingLoop.
    server.StepTicks(4, 100);

    // Step 5: Verify the granite stone was placed on the target log block.
    Assert.IsTrue(sentPlacePacket,
                  "Expected server to send InventoryUpdate for granite block.");
    Assert.AreEqual(granite, server.World.BlockAccessor.GetBlock(placePos));
    Assert.AreEqual(
        0, server.World.BlockAccessor.GetBlock(new BlockPos(4, 2, 4)).Id);
    Assert.AreEqual(oakLog, server.World.BlockAccessor.GetBlock(standLogPos));
    Assert.AreEqual(oakLog, server.World.BlockAccessor.GetBlock(targetLogPos));
  }

  [TestMethod]
  public void FillBlocksPlacesCuboidAndRejectsUnknownBlockCode() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);

    // FillBlocks automatically loads unloaded chunk column (0, 0).
    Cuboidi region = new(2, 1, 3, 5, 3, 5);
    Block granite = server.FillBlocks(region, "game:rock-granite");
    Assert.AreEqual(new AssetLocation("game:rock-granite"), granite.Code);

    // Every position inside [2,5) x [1,3) x [3,5) is filled; max bounds are
    // exclusive and remain air.
    Assert.AreEqual(granite.Id, server.World.BlockAccessor.GetBlockId(
                                    new BlockPos(2, 1, 3)));
    Assert.AreEqual(granite.Id, server.World.BlockAccessor.GetBlockId(
                                    new BlockPos(4, 2, 4)));
    Assert.AreEqual(
        0, server.World.BlockAccessor.GetBlockId(new BlockPos(5, 1, 3)));
    Assert.AreEqual(
        0, server.World.BlockAccessor.GetBlockId(new BlockPos(2, 3, 3)));
    Assert.AreEqual(
        0, server.World.BlockAccessor.GetBlockId(new BlockPos(2, 1, 5)));

    // Straddling a chunk boundary automatically loads all 4 overlapping chunk
    // columns ((0,0), (1,0), (0,1), (1,1)).
    Cuboidi crossChunk = new(31, 1, 31, 33, 2, 33);
    server.FillBlocks(crossChunk, "game:rock-granite");
    Assert.AreEqual(granite.Id, server.World.BlockAccessor.GetBlockId(
                                    new BlockPos(31, 1, 31)));
    Assert.AreEqual(granite.Id, server.World.BlockAccessor.GetBlockId(
                                    new BlockPos(32, 1, 32)));
    Assert.AreEqual(
        0, server.World.BlockAccessor.GetBlockId(new BlockPos(33, 1, 31)));

    server.FillBlocks(region, "game:air");
    Assert.AreEqual(
        0, server.World.BlockAccessor.GetBlockId(new BlockPos(2, 1, 3)));
    Assert.AreEqual(
        0, server.World.BlockAccessor.GetBlockId(new BlockPos(4, 2, 4)));

    Assert.ThrowsExactly<ArgumentException>(
        () => server.FillBlocks(region, "game:does-not-exist"));
  }

  [TestMethod]
  public void ClientLoopbackTransportDeliversHandshakeAndRoutesClientPackets() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    using TestServer server = new(options);

    Assert.IsTrue(server.CanConnectPlayers());

    Packet_Server ident =
        server.Server.CreatePacketIdentification(controlServerPrivilege: false);
    Assert.AreEqual(Packet_ServerIdEnum.ServerIdentification, ident.Id);
    Assert.IsNotNull(ident.Identification);

    Packet_Server worldMeta = server.Server.WorldMetaDataPacket();
    Assert.AreEqual(Packet_ServerIdEnum.WorldMetaData, worldMeta.Id);
    Assert.IsNotNull(worldMeta.WorldMetaData);

    Packet_Server assets = server.GetServerAssetsServerPacket();
    Assert.AreEqual(Packet_ServerIdEnum.ServerAssets, assets.Id);
    Assert.IsNotNull(assets.Assets);

    MockNetConnection connection = new();
    MockNetClient netClient = new(connection);
    try {
      ServerPlayer player = server.ConnectClientPlayer(
          "loopback", "uid-loopback", new Vec3d(4.5, 2.0, 4.5), connection);

      bool receivedIdent = false;
      bool receivedReady = false;
      while (netClient.ReadMessage() is NetIncomingMessage msg) {
        Packet_Server packet = new();
        Packet_ServerSerializer.DeserializeBuffer(msg.message,
                                                  msg.messageLength, packet);
        if (packet.Id == Packet_ServerIdEnum.ServerIdentification) {
          receivedIdent = true;
        } else if (packet.Id == Packet_ServerIdEnum.ServerReady) {
          receivedReady = true;
        }
      }
      Assert.IsTrue(receivedIdent,
                    "Expected ServerIdentification via MockNetClient.");
      Assert.IsTrue(receivedReady, "Expected ServerReady via MockNetClient.");

      byte[] joinBytes =
          Packet_ClientSerializer.SerializeToBytes(new Packet_Client {
            Id = Packet_ClientIdEnum.RequestJoin,
            RequestJoin =
                new Packet_ClientRequestJoin { Language = Lang.CurrentLocale }
          });
      netClient.Send(joinBytes);

      bool receivedWorldMeta = false;
      bool receivedAssets = false;
      Stopwatch sw = Stopwatch.StartNew();
      while ((!receivedWorldMeta || !receivedAssets) &&
             sw.ElapsedMilliseconds < 5000) {
        server.StepTicks(1, 50);
        bool drainedAny = false;
        while (netClient.ReadMessage() is NetIncomingMessage msg) {
          drainedAny = true;
          Packet_Server packet = new();
          Packet_ServerSerializer.DeserializeBuffer(msg.message,
                                                    msg.messageLength, packet);
          if (packet.Id == Packet_ServerIdEnum.WorldMetaData) {
            receivedWorldMeta = true;
          } else if (packet.Id == Packet_ServerIdEnum.ServerAssets) {
            receivedAssets = true;
          }
        }
        if (!drainedAny && (!receivedWorldMeta || !receivedAssets)) {
          Thread.Sleep(1);
        }
      }
      Assert.IsTrue(receivedWorldMeta, "Expected WorldMetaData after join.");
      Assert.IsTrue(receivedAssets, "Expected ServerAssets after join.");

      NoopUdpNetClient udp = new();
      udp.Connect("127.0.0.1", 0);
      udp.Send(new Packet_UdpPacket());
      udp.EnqueuePacket(new Packet_UdpPacket());
      Assert.IsNull(udp.ReadMessage());

      server.DisconnectPlayer(player);
    } finally {
      netClient.Dispose();
    }
    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected server errors:\n" +
                       server.Logger.FormatCapturedLogs());
  }
}
