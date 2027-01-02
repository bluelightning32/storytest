using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

using Delightful.StoryTest.Extensions;

using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Server;
using Vintagestory.Server.Systems;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Hosts a real Vintage Story <see cref="ServerMain"/> inside a .NET unit
/// test process, mirroring the startup, main loop, and shutdown orchestration
/// normally performed by <c>ServerProgram</c> and <c>ServerMain</c>.</para>
///
/// <para>Wherever Vintage Story already encapsulates behavior in a
/// <see cref="ServerSystem"/> or networking interface, <see cref="TestServer"/>
/// installs a fake subsystem (see <c>docs/architecture.md</c> for the full
/// catalog of fake subsystems). Only process-level bootstrap, stepping, and
/// teardown steps that happen outside those hooks (or that sleep on wall-clock
/// time in real <c>ServerMain</c>) live directly in this class.</para>
/// </summary>
public class TestServer : IDisposable {
  public ServerMain Server;
  public readonly ServerOptions Options;
  public IWorldAccessor World => Server.World;

  public ICoreServerAPI Api => (ICoreServerAPI)Server.Api;

  /// <summary>
  /// Gets the <see cref="TestLogger"/> attached to this server (or <c>null</c>
  /// if <see cref="ServerOptions.Logger"/> was replaced with a non-StoryTest
  /// logger).
  /// </summary>
  public TestLogger Logger => Options.Logger as TestLogger;

  public ServerSystem[] Systems {
    get { return Server.Systems; }
  private
    set { Server.Systems = value; }
  }

  private readonly MockNetServer _mockNetServer = new();
  private readonly NoopUdpNetServer _noopUdpNetServer = new();
  private bool _disposed;
  private int _nextClientId = 1;

  public TestServer() : this(new ServerOptions()) {}

  /// <summary>
  /// Boots a <see cref="ServerMain"/> configured by <paramref name="options"/>.
  /// Mirrors <c>ServerProgram</c>'s constructor and <c>ServerProgram.Main</c>
  /// (setting <c>GamePaths</c>, logger, <c>Lang.PreLoad</c>, constructing
  /// <see cref="ServerMain"/>, and calling <see cref="ServerMain.Launch"/>),
  /// all of which execute before <see cref="ServerMain.Launch"/> creates any
  /// <see cref="ServerSystem"/>.
  /// </summary>
  public TestServer(ServerOptions options) {
    ArgumentNullException.ThrowIfNull(options);
    if (options.Tier > ServerOptions.MaxTier) {
      string reason = $"Skipped: test requires Tier {options.Tier} " +
                      $"(max tier is {ServerOptions.MaxTier}).";
      options.SkipHandler(reason);
      throw new InvalidOperationException(
          "ServerOptions.SkipHandler returned without throwing a test-skip " +
          $"exception ({reason}).");
    }

    // Validate additional mod paths upfront so invalid or missing paths fail
    // fast before acquiring TestServerScope or booting ServerMain. The parsed
    // result is discarded because FakeServerSystemModHandler and
    // FakeClientSystemModHandler re-parse options.AdditionalModPaths when
    // loading mods.
    _ = ModLoaderHelper.ParseAdditionalModPaths(options.AdditionalModPaths);

    Options = options;
    string vsPath = AddVintageStoryPath.GetValidatedVintageStoryPath();

    SetVSAssetsPath(vsPath);
    TestServerScope.Instance.Acquire(this);

    try {
      // Mirrors ServerProgram..ctor's GamePaths.EnsurePathsExist() for Logs/.
      // Even NullLogger scans GamePaths.Logs in Logger's base constructor to
      // archive old log files, so the directory must exist first.
      Directory.CreateDirectory(GamePaths.Logs);

      // Mirrors ServerProgram.Main setting ServerMain.Logger before
      // constructing ServerMain, and ServerMain.Launch / Stop initializing
      // FrameProfiler.
      ServerMain.Logger = options.Logger;
      ServerMain.FrameProfiler ??= new FrameProfilerUtil((string _) => {});

      string[] rawArgs = [];
      ServerProgramArgs programArgs = new();
      // A real dedicated multiplayer server passes isDedicatedServer: true
      // (the constructor default), which starts a stdin ServerConsole, binds
      // TCP/UDP sockets in AfterConfigLoaded(), enables public advertising,
      // UPnP, and default multiplayer whitelisting, and serializes
      // Packet_ServerAssets into bytes on startup. TestServer passes false
      // (matching Vintage Story's singleplayer integrated server) with
      // ReducedServerThreads = true to skip sockets, console stdin, and
      // unneeded packet serialization.
      //
      // ServerProgram.Main assigns exitState before calling Launch().
      Server = new(options.ServerArgs, rawArgs, programArgs,
                   false) { exitState = new GameExitState(),
                            ReducedServerThreads = true };
      Server.MainSockets[0] = _mockNetServer;
      Server.UdpSockets[0] = _noopUdpNetServer;
      Server.UdpSockets[1] = _noopUdpNetServer;

      FakeMain(vsPath);

      FakeLaunch(vsPath);
    } catch {
      TestServerScope.Instance.Release(this);
      throw;
    }
  }

  /// <summary>
  /// Mirrors the pre-launch initialization in <c>ServerProgram.Main</c>
  /// (assigning <c>TyronThreadPool.Inst.Logger</c> and calling
  /// <c>Lang.PreLoad</c> so translation key fallback works without loading full
  /// locale files).
  /// </summary>
  private void FakeMain(string vsPath) {
    TyronThreadPool.Inst.Logger = Options.Logger;
    Lang.PreLoad(Options.Logger, Path.Combine(vsPath, "assets"));
  }

  /// <summary>
  /// Waits for Vintage Story's background <c>BuildServerAssetsPacket</c> task
  /// (queued on <see cref="TyronThreadPool"/> during launch) to finish running.
  /// </summary>
  internal void WaitForServerAssetsPacket() {
    // WaitOnBuildServerAssetsPacket() returns as soon as serverAssetsPacket is
    // published under serverAssetsPacketLock, just before
    // BuildServerAssetsPacket logs its final VerboseDebug message and exits.
    // Poll TyronThreadPool.Inst.RunningTasks until "serverassetspacket"
    // finishes so it cannot log into a disposed server or overlap TestClient
    // startup.
    Server.WaitOnBuildServerAssetsPacket();
    Stopwatch packetWait = Stopwatch.StartNew();
    while (packetWait.ElapsedMilliseconds < 5000 &&
           TyronThreadPool.Inst.RunningTasks.Values.Contains(
               "serverassetspacket")) {
      Thread.Sleep(1);
    }
  }

  /// <summary>
  /// Waits for <c>BuildServerAssetsPacket</c> and returns the in-memory
  /// <see cref="Packet_Server"/> wrapping <c>Packet_ServerAssets</c> for
  /// <c>TestClient</c>'s assets-only startup.
  /// </summary>
  internal Packet_Server GetServerAssetsServerPacket() {
    WaitForServerAssetsPacket();
    return Server.GetServerAssetsServerPacket();
  }

  /// <summary>
  /// Returns whether this server has both <c>ServerSystemSupplyChunks</c> and
  /// <see cref="ServerSystemEntitySimulation"/>; used by <c>TestClient</c> to
  /// choose connected loopback mode vs. assets-only mode (distinct from
  /// server-only <see cref="ConnectPlayer(string, string, Vec3d)"/>, which also
  /// works on Tier 1).
  /// </summary>
  internal bool SupportsConnectedClient() {
    bool hasSupplyChunks = false;
    bool hasEntitySim = false;
    foreach (ServerSystem system in Server.Systems) {
      if (system.GetType().FullName ==
          "Vintagestory.Server.ServerSystemSupplyChunks") {
        hasSupplyChunks = true;
      } else if (system is ServerSystemEntitySimulation) {
        hasEntitySim = true;
      }
    }
    return hasSupplyChunks && hasEntitySim;
  }

  /// <summary>
  /// <para>Shuts down and disposes <see cref="Server"/>, mirroring
  /// <c>ServerProgram.Main</c>'s exit sequence (<c>ServerMain.Stop</c> followed
  /// by <c>ServerMain.Dispose</c>).</para>
  ///
  /// <para>Cancels this server's <c>ServerThreadsCts</c>, joins its threads,
  /// and calls <c>ShutDown()</c> on its <c>ServerThreadLoops</c> instead of
  /// mutating process-global <c>ServerThread.shouldExit</c> or waiting through
  /// <c>ServerMain.Stop</c>'s 500 ms grace-timer polling loop, so concurrent
  /// <see cref="TestServer"/> instances are unaffected. Also waits for
  /// <c>BuildServerAssetsPacket</c> to finish on <c>TyronThreadPool</c> before
  /// <c>ServerMain.Dispose</c> nulls static <c>ServerMain.Logger</c>.</para>
  /// </summary>
  public void Dispose() {
    if (_disposed) {
      return;
    }
    _disposed = true;

    try {
      // Vintage Story itself has a shutdown race here: ServerMain.Launch()
      // queues BuildServerAssetsPacket on TyronThreadPool (task name
      // "serverassetspacket"), and neither ServerMain.Stop() nor
      // ServerMain.Dispose() waits for it before ServerMain.Dispose() nulls
      // static ServerMain.Logger. Normal servers stay running long enough that
      // the task finishes beforehand, but short-lived unit tests dispose
      // milliseconds after launch and reliably hit NullReferenceException when
      // the task logs.
      WaitForServerAssetsPacket();

      // Mirrors ServerMain.Stop() setting stopped/exitState before calling
      // Server.EnterRunPhase(EnumServerRunPhase.Shutdown) below. HardExit
      // causes FakeServerSystemLoadAndSaveGame.OnBeginShutdown() to skip
      // save-on-shutdown, and EnterRunPhase(Shutdown) invokes
      // FakeServerSystemModHandler.OnBeginShutdown() to dispose ModSystems.
      Server.stopped = true;
      Server.exitState.Mode = EnumExitMode.HardExit;
      // TestServerScope.Release() restores ServerMain.Logger to a surviving
      // server after disposal finishes. Set it to this server's logger first
      // so Shutdown and Exit logs emitted below go to this server's logger
      // even if a newer overlapping TestServer replaced the global field.
      ServerMain.Logger = Options.Logger;
      Server.EnterRunPhase(EnumServerRunPhase.Shutdown);

      // Normal VS: ServerMain.Stop() sets process-global
      // ServerThread.shouldExit = true and polls in 500 ms increments before
      // cancelling ServerThreadsCts.
      // Why TestServer differs: ServerThread.shouldExit is shared across every
      // ServerThread in the process, so setting it would also stop threads
      // belonging to any concurrently running TestServer, and the 500 ms poll
      // slows every test down.
      // What TestServer does: Cancel only this server's per-instance
      // ServerThreadsCts (checked on every ServerThread's 1 ms loop; UdpSending
      // and clientPacketsParser check per-instance Server.stopped / exitState),
      // join this server's threads directly, and invoke ShutDown() on this
      // server's ServerThreadLoops so OnSeperateThreadShutDown() still runs.
      Server.ServerThreadsCts.Cancel();
      foreach (Thread thread in Server.Serverthreads) {
        if (thread.IsAlive) {
          thread.Join(1000);
        }
      }
      foreach (ServerThread threadLoop in Server.ServerThreadLoops) {
        threadLoop.ShutDown();
      }
      // Mirrors ServerMain.Stop() closing the game database so
      // FakeGameDbConnection is disposed even when StartServerThreads is false
      // (and ServerThreadLoops was cleared before Shutdown).
      Server.ChunkThread?.GameDatabase?.CloseConnection();

      // Mirrors ServerMain.Stop entering Exit so Server.DidExit() becomes true.
      Server.EnterRunPhase(EnumServerRunPhase.Exit);

      // Mirrors ServerProgram.Main calling server.Dispose() after Stop().
      Server.Dispose();
    } finally {
      TestServerScope.Instance.Release(this);
    }
    GC.SuppressFinalize(this);
  }

  /// <summary>
  /// Registers an offline <see cref="ServerPlayer"/> backed by a
  /// <see cref="ConnectedClient"/>, reusing Vintage Story's
  /// <c>ConnectedClient.Initialise</c> (normally called in
  /// <c>ServerMain.HandleClientPacket_mainthread</c> on <c>NewConnection</c>)
  /// and <c>ConnectedClient.LoadOrCreatePlayerData</c> (normally called in
  /// <c>ServerMain.FinalizePlayerIdentification</c>).
  /// </summary>
  public ServerPlayer GetOrAddPlayer(string name, string uid) {
    if (Server.PlayersByUid.TryGetValue(uid, out ServerPlayer player)) {
      return player;
    }
    return CreateOfflinePlayer(name, uid);
  }

  private ServerPlayer CreateOfflinePlayer(string name, string uid) {
    Server.PlayerDataManager.GetOrCreateServerPlayerData(uid, name);
    ConnectedClient client = new(_nextClientId++) { FallbackPlayerName = name };
    client.Initialise();
    client.LoadOrCreatePlayerData(Server, name, uid);

    ServerPlayer player = client.Player;
    player.Client = client;
    return player;
  }

  /// <summary>
  /// <para>Brings a fake <see cref="ServerPlayer"/> online in
  /// <see cref="EnumClientState.Playing"/> at <paramref name="position"/>,
  /// backed by a default <see cref="MockNetConnection"/>.</para>
  /// </summary>
  /// <param name="name">Display name for the player.</param>
  /// <param name="uid">Unique player identifier.</param>
  /// <param name="position">Initial world position of the player.</param>
  /// <returns>The connected playing <see cref="ServerPlayer"/>.</returns>
  public ServerPlayer ConnectPlayer(string name, string uid, Vec3d position) {
    return ConnectPlayer(name, uid, position, new MockNetConnection());
  }

  /// <summary>
  /// <para>Brings a fake <see cref="ServerPlayer"/> online in
  /// <see cref="EnumClientState.Playing"/> at <paramref name="position"/>,
  /// backed by <paramref name="connection"/> (typically a
  /// <see cref="MockNetConnection"/>; see its docs for packet inspection,
  /// replies, and ping handling).</para>
  ///
  /// <para>Performs synchronous entity spawning at <paramref name="position"/>
  /// (instead of <c>ServerMain.FinalizePlayerIdentification</c>) and then
  /// invokes Vintage Story's real <c>HandleRequestJoin</c>,
  /// <c>HandleClientLoaded</c>, and <c>HandlePlayerReady</c> handlers (firing
  /// <see cref="ServerSystem.OnPlayerJoin"/>,
  /// <see cref="ServerSystem.OnPlayerJoinPost"/>, <c>PlayerJoin</c>,
  /// <c>PlayerCreate</c> on first join, <c>PlayerNowPlaying</c>, and
  /// <c>PlayerReady</c>). Required for systems that need a live online client
  /// in <c>ServerMain.Clients</c>, such as <c>PhysicsManager</c> entity
  /// tracking, <c>ServerSystemEntitySimulation</c>,
  /// <c>ServerSystemInventory</c>, and
  /// <c>ServerSystemClientAwareness</c>.</para>
  /// </summary>
  /// <param name="name">Display name for the player.</param>
  /// <param name="uid">Unique player identifier.</param>
  /// <param name="position">Initial world position of the player.</param>
  /// <param name="connection">Loopback connection backing the client.</param>
  /// <returns>The connected playing <see cref="ServerPlayer"/>.</returns>
  public ServerPlayer ConnectPlayer(string name, string uid, Vec3d position,
                                    NetConnection connection) {
    return ConnectPlayerInternal(name, uid, position, connection,
                                 sendServerIdentification: false);
  }

  /// <summary>
  /// Registers a player backed by <paramref name="connection"/> and sends
  /// <c>Packet_ServerIdentification</c> and <c>Packet_ServerReady</c> so a
  /// paired <c>TestClient</c> drives the real <c>RequestJoin</c> handshake.
  /// </summary>
  internal ServerPlayer ConnectClientPlayer(string name, string uid,
                                            Vec3d position,
                                            MockNetConnection connection) {
    return ConnectPlayerInternal(name, uid, position, connection,
                                 sendServerIdentification: true);
  }

  private ServerPlayer ConnectPlayerInternal(string name, string uid,
                                             Vec3d position,
                                             NetConnection connection,
                                             bool sendServerIdentification) {
    ArgumentNullException.ThrowIfNull(position);
    ArgumentNullException.ThrowIfNull(connection);

    ServerPlayer player;
    ConnectedClient client;
    if (Server.PlayersByUid.TryGetValue(uid, out ServerPlayer existing) &&
        existing.Client is ConnectedClient existingClient) {
      if (Server.Clients.ContainsKey(existingClient.Id)) {
        existing.Entity.Pos.SetPos(position);
        return existing;
      }
      // Reuse the offline player created by GetOrAddPlayer before first join.
      player = existing;
      client = existingClient;
    } else {
      // First join or reconnect after DisconnectPlayer cleared player.Client.
      // LoadOrCreatePlayerData reuses saved ServerWorldPlayerData when present
      // (leaving IsNewEntityPlayer false on reconnect).
      player = CreateOfflinePlayer(name, uid);
      client = player.Client;
    }

    // Cannot call ServerMain.FinalizePlayerIdentification directly: it spawns
    // at GetSpawnPosition/GetJoinPosition instead of the caller's position, and
    // when spawnRadius > 0 or the default spawn chunk is unloaded (always true
    // in Tier 2 EmptyWorld), it enqueues an async chunk load on fastChunkQueue
    // and returns without calling SpawnEntity.
    // ServerMain.HandleRequestJoin -> BroadcastPlayerData -> GetSpawnPosition
    // falls back to SaveGameData.DefaultSpawn ?? mapMiddleSpawnPos and throws
    // NullReferenceException when both are null (as in Tier 1 AssetsOnly, where
    // ServerSystemSupplyChunks is excluded). Clamp y >= 1 so
    // EntityPosFromSpawnPos does not query unloaded terrain height.
    if (Api.WorldManager.SaveGame.DefaultSpawn == null &&
        Server.mapMiddleSpawnPos == null) {
      Server.mapMiddleSpawnPos = new PlayerSpawnPos(
          (int)position.X, Math.Max(1, (int)position.Y), (int)position.Z);
    }
    player.Entity.WatchedAttributes.SetString("playerUID", uid);
    player.Entity.Pos.SetPos(position);
    Server.SpawnEntity(player.Entity);
    player.Entity.SetName(name);

    // Attach the supplied connection and register the client before invoking
    // Vintage Story's real post-identification packet handlers.
    connection.client = client;
    if (connection is MockNetConnection mockConnection) {
      mockConnection.Attach(_mockNetServer);
    }
    client.Socket = connection;
    client.FallBackToTcp = true;
    client.IsNewClient = false;
    client.Ping.SetTimeoutThreshold(Server.Config.ClientConnectionTimeout);
    if (sendServerIdentification && client.WorldData.Viewdistance < 64) {
      // Ensure ServerSystemSendChunks sends chunks around the connected
      // TestClient's spawn position.
      client.WorldData.Viewdistance = 64;
    }
    Server.Clients[client.Id] = client;

    if (sendServerIdentification) {
      // Paired TestClient runs Vintage Story's real handshake: it receives
      // ServerIdentification (loading client mods) and ServerReady, then sends
      // Packet_Client.RequestJoin over MockNetClient so ServerMain's real
      // HandleRequestJoin sends WorldMetaData, ServerAssets, and PlayerData
      // only after client mods have registered their ClassRegistry mappings.
      Server.SendServerIdentification(player);
      Server.SendServerReady(player);
      return player;
    }

    // Standalone ConnectPlayer (without a live TestClient) drives the join
    // transitions directly so the player enters Playing without needing a
    // client process. Cannot call ClientPackets.RequestJoin() here because it
    // reads ClientSettings.Language, whose static constructor mutates
    // RuntimeEnv.GUIScale and dereferences ScreenManager.Platform.Logger
    // (null in headless server tests) if loading fails.
    Server.HandleRequestJoin(
        new Packet_Client {
          Id = Packet_ClientIdEnum.RequestJoin,
          RequestJoin =
              new Packet_ClientRequestJoin { Language = Lang.CurrentLocale }
        },
        client);
    Server.HandleClientLoaded(
        new Packet_Client { Id = Packet_ClientIdEnum.ClientLoaded }, client);
    Server.HandlePlayerReady(
        new Packet_Client { Id = Packet_ClientIdEnum.ClientPlaying }, client);
    return player;
  }

  /// <summary>
  /// Disconnects an online fake <see cref="ServerPlayer"/> using the same
  /// sequence as <c>ServerMain.HandleClientPacket_mainthread</c> on a clean
  /// <c>NetworkMessageType.Disconnect</c>: fires <c>PlayerLeave</c> and calls
  /// <see cref="ServerMain.DisconnectPlayer"/> (firing <c>PlayerDisconnect</c>
  /// and <see cref="ServerSystem.OnPlayerDisconnect"/>, despawning the player
  /// entity, removing the client from <c>ServerMain.Clients</c>, and clearing
  /// <c>player.Client</c>). Safe to call if the player is already offline.
  /// </summary>
  /// <param name="player">The player to disconnect.</param>
  public void DisconnectPlayer(ServerPlayer player) {
    ArgumentNullException.ThrowIfNull(player);
    ConnectedClient client = player.Client;
    if (client == null || !Server.Clients.ContainsKey(client.Id)) {
      return;
    }

    Server.EventManager.TriggerPlayerLeave(player);
    Server.DisconnectPlayer(client);
  }

  /// <summary>
  /// Sets <c>GamePaths.AssetsPath</c> to the Vintage Story installation's
  /// <c>assets/</c> directory. Normally <c>GamePaths</c>'s static constructor
  /// derives <c>AssetsPath</c> from
  /// <c>AppDomain.CurrentDomain.BaseDirectory</c> (the game install folder),
  /// which in a test runner points to the test output directory instead.
  /// </summary>
  /// <param name="vsPath">Location where Vintage Story is installed.</param>
  static private void SetVSAssetsPath(string vsPath) {
    PropertyInfo assetsPathProp = typeof(GamePaths).GetProperty("AssetsPath");
    assetsPathProp.GetSetMethod(true).Invoke(null,
                                             [Path.Combine(vsPath, "assets")]);
  }

  /// <summary>
  /// Installs <see cref="FakeServerSystemHeartbeat"/> onto
  /// <c>ServerMain.HeartbeatSystem</c> and calls the real
  /// <see cref="ServerMain.Launch"/>. Because <c>ServerMain.Launch</c> creates
  /// all 33 <see cref="ServerSystem"/>s and 5 core threads internally with no
  /// configuration hook, hooking <c>HeartbeatSystem</c> is how
  /// <see cref="TestServer"/> intercepts launch to substitute fake subsystems
  /// and remove disallowed systems/threads.
  /// </summary>
  private void FakeLaunch(string vsPath) {
    FakeServerSystemHeartbeat heartBeat =
        FakeServerSystemHeartbeat.Install(Server);
    heartBeat.BeginInitialization += () => OnBeginInitialization(vsPath);
    heartBeat.BeginRunGame += OnBeginRunGame;

    Server.Launch();

    // ServerMain.Launch() starts Server.totalUnpausedTime so real wall-clock
    // time advances ElapsedMilliseconds on a live server. Stop it once launch
    // finishes so ElapsedMilliseconds stays frozen between calls and advances
    // by exact simulated milliseconds only when tests call StepTicks().
    Server.totalUnpausedTime.Stop();
  }

  /// <summary>
  /// Runs from <see cref="FakeServerSystemHeartbeat.OnBeginInitialization"/>
  /// right after <see cref="ServerMain.Launch"/> populates
  /// <c>ServerMain.Systems</c> and <c>ServerMain.Serverthreads</c>. Substitutes
  /// required fake subsystems, filters <c>ServerMain.Systems</c> per
  /// <see cref="ServerOptions"/>, and strips dedicated threads whose owning
  /// system was excluded.
  /// </summary>
  private void OnBeginInitialization(string vsPath) {
    ServerSystem[] originalSystems = Systems;
    List<ServerSystem> newSystems = [];
    bool hasRelight = false;
    bool hasCompressChunks = false;
    bool hasBlockSimulation = false;
    bool hasUdpNetwork = false;
    bool hasChunkThreadSystem = false;

    for (int i = 0; i < originalSystems.Length; ++i) {
      MaybeReplaceServerSystem(vsPath, ref originalSystems[i]);
      if (Options.IsServerSystemAllowed(originalSystems[i].GetType())) {
        ServerSystem system = originalSystems[i];
        newSystems.Add(system);
        if (system is ServerSystemRelight) {
          hasRelight = true;
        } else if (system.GetType().Name == "ServerSystemCompressChunks") {
          hasCompressChunks = true;
        } else if (system is ServerSystemBlockSimulation) {
          hasBlockSimulation = true;
        } else if (system is ServerUdpNetwork) {
          hasUdpNetwork = true;
        } else if (system is FakeServerSystemLoadAndSaveGame ||
                   system.GetType().Name == "ServerSystemSupplyChunks" ||
                   system.GetType().Name == "ServerSystemUnloadChunks") {
          hasChunkThreadSystem = true;
        }
      } else {
        // ServerMain.EnterRunPhase(Initialization) caches the original Systems
        // array before iterating. Replacing rejected slots in place with
        // NoOpServerSystem prevents systems after HeartbeatSystem from running
        // OnBeginInitialization in the in-flight loop, while assigning the
        // filtered array below prevents them from running in later phases.
        if (originalSystems[i] is ServerUdpNetwork udpNetwork) {
          // ServerUdpNetwork constructs PhysicsManager in its constructor,
          // which immediately registers PhysicsManager.ServerTick as a game
          // tick listener. When ServerUdpNetwork is excluded (such as in Tier 1
          // AssetsOnly), OnBeginInitialization never runs
          // physicsManager.Init(), leaving physicsManager.es null and crashing
          // StepTicks() once any entity (such as a connected player) is
          // spawned. Disposing physicsManager unregisters that listener
          // cleanly.
          udpNetwork.physicsManager?.Dispose();
        }
        ReplaceChunkThreadSystemWithNoOp(originalSystems[i]);
        originalSystems[i] = new NoOpServerSystem(Server);
      }
    }
    Systems = [..newSystems];

    // ServerMain.Launch populates Serverthreads before Initialization and
    // starts every thread right after RunGame. Strip all threads when
    // StartServerThreads is false, or strip individual threads whose owning
    // ServerSystem was excluded above.
    if (!Options.StartServerThreads) {
      Server.Serverthreads.Clear();
      Server.ServerThreadLoops.Clear();
      return;
    }

    if (!hasRelight) {
      // The Relight thread stops the server if ServerSystemRelight is absent.
      RemoveServerThread("Relight");
    }
    if (!hasCompressChunks) {
      RemoveServerThread("CompressChunks");
    }
    if (!hasBlockSimulation) {
      RemoveServerThread("ServerBlockTicks");
    }
    if (!hasUdpNetwork) {
      // ServerUdpNetwork owns PhysicsManager (constructing it in
      // ServerUdpNetwork's constructor), and the dependency with
      // ServerSystemEntitySimulation goes both ways:
      // ServerUdpNetwork.OnBeginInitialization wires es.physicsManager = this
      // (throwing if ServerSystemEntitySimulation is missing), and
      // ServerSystemEntitySimulation dereferences physicsManager and
      // Server.ServerUdpNetwork.physicsManager.
      //
      // ServerMain.Launch() creates the "UdpSending" thread for
      // ServerUdpNetwork. Because TestServer sets ReducedServerThreads = true,
      // PhysicsManager clamps maxPhysicsThreads = 1 and skips creating
      // "physicsManager2..N" (named via LoadBalancer) and
      // "physicsManagerHelper" threads altogether, so only "UdpSending" needs
      // to be removed here.
      RemoveServerThread("UdpSending");
    }
    if (!hasChunkThreadSystem) {
      RemoveServerThread("chunkdbthread");
    }
  }

  /// <summary>
  /// Runs from <see cref="FakeServerSystemHeartbeat.OnBeginRunGame"/> right
  /// before <see cref="ServerMain.Launch"/> starts <c>Serverthreads</c>.
  /// Removes any threads registered after <see cref="OnBeginInitialization"/>
  /// by <see cref="ModSystem"/> calls to <c>AddServerThread</c> (such as
  /// <c>PathfindingAsync</c> or <c>LeafBlockDecay</c>) when
  /// <see cref="ServerOptions.StartServerThreads"/> is false.
  /// </summary>
  private void OnBeginRunGame() {
    if (!Options.StartServerThreads) {
      Server.Serverthreads.Clear();
      Server.ServerThreadLoops.Clear();
    }
  }

  private void ReplaceChunkThreadSystemWithNoOp(ServerSystem deniedSystem) {
    ServerSystem[] chunkSystems = Server.ChunkThread.serversystems;
    for (int i = 0; i < chunkSystems.Length; ++i) {
      if (chunkSystems[i] == deniedSystem) {
        chunkSystems[i] = new NoOpServerSystem(Server);
      }
    }
  }

  /// <summary>
  /// Removes threads named <paramref name="threadName"/> from
  /// <c>Server.Serverthreads</c> and <c>Server.ServerThreadLoops</c>. Called
  /// only from <see cref="OnBeginInitialization"/>, before
  /// <see cref="ServerMain.Launch"/> calls <c>serverthread.TryStart()</c> after
  /// <c>RunGame</c>; every thread in <c>Server.Serverthreads</c> is still
  /// unstarted at that point, so nothing needs to be stopped or joined.
  /// </summary>
  private void RemoveServerThread(string threadName) {
    Server.Serverthreads.RemoveAll((Thread thread) =>
                                       thread.Name == threadName);
    Server.ServerThreadLoops.RemoveAll((ServerThread loop) =>
                                           loop.ThreadName == threadName);
  }

  private void MaybeReplaceServerSystem(string vsPath,
                                        ref ServerSystem serverSystem) {
    if (serverSystem.GetType() == typeof(ServerSystemModHandler)) {
      FakeServerSystemModHandler fakeSystem =
          FakeServerSystemModHandler.Install(Server, Options, vsPath);
      fakeSystem.OnLoadAssetsDone += OnLoadAssetsDone;
      serverSystem = fakeSystem;
    } else if (serverSystem.GetType() == typeof(ServerSystemLoadConfig)) {
      serverSystem = new FakeServerSystemLoadConfig(Server);
    } else if (serverSystem.GetType().Name == "ServerSystemLoadAndSaveGame") {
      // ServerSystemLoadAndSaveGame is internal in VintagestoryLib, so check
      // its type name instead of typeof().
      FakeServerSystemLoadAndSaveGame fakeSystem =
          new(serverSystem, !Options.LoadCreativeMod);
      serverSystem = fakeSystem;
    }
  }

  /// <summary>
  /// Backward-compatibility fallbacks for callers using custom
  /// <see cref="ServerOptions"/> that explicitly exclude
  /// <see cref="ServerSystemBlockSimulation"/> or <c>ServerSystemCalendar</c>.
  /// In real Vintage Story (and in all default StoryTest tiers),
  /// <c>ServerSystemBlockSimulation.OnBeginModsAndConfigReady</c> calls
  /// <c>OnLoadedNative</c> and
  /// <c>ServerSystemCalendar.OnBeginModsAndConfigReady</c> constructs
  /// <c>GameWorldCalendar</c>, so both blocks below are skipped.
  /// </summary>
  private void OnLoadAssetsDone() {
    ServerCoreAPI api = (ServerCoreAPI)Server.Api;
    bool hasBlockSimulation =
        Systems.Any((ServerSystem s) => s is ServerSystemBlockSimulation);
    if (!hasBlockSimulation) {
      foreach (Item item in Server.World.Items) {
        item?.OnLoadedNative(api);
      }
      foreach (Block block in Server.World.Blocks) {
        block?.OnLoadedNative(api);
      }
    }

    bool hasCalendar = Systems.Any((ServerSystem s) => s.GetType().Name ==
                                                       "ServerSystemCalendar");
    if (!hasCalendar) {
      IAsset sunlight =
          Server.AssetManager.Get("textures/environment/sunlight.png");
      Server.GameWorldCalendar = new GameCalendar(sunlight, 0, 1L);
    }
  }

  /// <summary>
  /// Deterministically advances the server main loop by
  /// <paramref name="count"/> ticks of 50 ms each without sleeping.
  /// </summary>
  /// <param name="count">Number of server ticks to execute.</param>
  public void StepTicks(int count) { StepTicks(count, 50); }

  /// <summary>
  /// <para>Deterministically advances the server main loop by
  /// <paramref name="count"/> ticks of <paramref name="stepMillis"/> simulated
  /// milliseconds each without sleeping.</para>
  ///
  /// <para>Advances <c>ServerMain.totalUnpausedTime</c> (which
  /// <see cref="TestServer"/> stops once launch completes, so
  /// <c>ServerMain.ElapsedMilliseconds</c> advances deterministically by exact
  /// simulated milliseconds with no wall-clock drift) and mirrors the core loop
  /// of <c>ServerMain.Process</c> (normally driven by
  /// <c>ServerProgram.Main</c>'s <c>while (!exitState.Exit)</c> loop): ticking
  /// <see cref="ServerSystem.OnServerTick"/>, invoking
  /// <c>EventManager.TriggerGameTick</c>, and draining
  /// <c>ServerMain.ProcessMain</c>.</para>
  ///
  /// <para>Cannot call <c>ServerMain.Process</c> directly because it sleeps on
  /// wall-clock time. Like real <c>ServerMain.Process</c>, this runs on the
  /// main thread without pausing background <c>ServerThread</c>s; with
  /// <c>ReducedServerThreads = true</c>, <c>PhysicsManager</c> also runs
  /// synchronously inline during <c>TriggerGameTick</c>.</para>
  /// </summary>
  /// <param name="count">Number of server ticks to execute.</param>
  /// <param name="stepMillis">Simulated milliseconds per tick.</param>
  public void StepTicks(int count, int stepMillis) {
    ArgumentOutOfRangeException.ThrowIfNegative(count);
    ArgumentOutOfRangeException.ThrowIfNegative(stepMillis);

    for (int tick = 0; tick < count; ++tick) {
      Server.totalUnpausedTime.AdvanceMilliseconds(stepMillis);
      long elapsedMs = Server.ElapsedMilliseconds;
      foreach (ServerSystem system in Systems) {
        long diff = elapsedMs - system.millisecondsSinceStart;
        if (diff > system.GetUpdateInterval()) {
          system.millisecondsSinceStart = elapsedMs;
          system.OnServerTick((float)diff / 1000f);
        }
      }
      Server.EventManager.TriggerGameTick(elapsedMs, Server);
      // Drain queued main-thread tasks (ProcessMainThreadTasks) and any pending
      // client packets, matching the end of ServerMain.Process().
      Server.ProcessMain();
    }
  }

  /// <summary>
  /// Keeps draining <c>ServerMain.ProcessMainThreadTasks</c> (normally called
  /// each tick by <c>ServerMain.ProcessMain</c>) until <paramref name="cond"/>
  /// becomes true or <paramref name="timeoutMillis"/> elapses.
  /// </summary>
  /// <param name="timeoutMillis">how long to wait</param>
  /// <param name="cond">the condition to check</param>
  /// <returns>true if the condition was achieved before the timeout</returns>
  public bool RunMainTasksUntil(int timeoutMillis, Func<bool> cond) {
    Stopwatch watch = Stopwatch.StartNew();

    while (watch.ElapsedMilliseconds < timeoutMillis) {
      if (cond()) {
        return true;
      }
      Thread.Sleep(1);
      Server.ProcessMainThreadTasks();
    }
    return false;
  }

  /// <summary>
  /// Pauses or unpauses <c>ServerMain.chunkThread</c> (<c>chunkdbthread</c>),
  /// the background <see cref="ServerThread"/> that normally executes
  /// <c>ServerSystemSupplyChunks</c>, <c>ServerSystemLoadAndSaveGame</c>, and
  /// <c>ServerSystemUnloadChunks</c>.
  /// </summary>
  /// <param name="pause">true to pause the thread, or false to unpause</param>
  /// <returns>true if the thread was previously paused.</returns>
  public bool SetChunkDBThreadPaused(bool pause) {
    return Server.ChunkThread.SetPaused(pause);
  }

  public ServerSystem GetServerSystemSupplyChunks() {
    ServerSystem[] systems = Server.ChunkThread.serversystems;
    Type serverSystemSupplyChunksType = Server.GetType().Assembly.GetType(
        "Vintagestory.Server.ServerSystemSupplyChunks");

    foreach (ServerSystem system in systems) {
      if (serverSystemSupplyChunksType.IsInstanceOfType(system)) {
        return system;
      }
    }
    throw new InvalidOperationException(
        "Server is missing the SystemSupplyChunks");
  }

  /// <summary>
  /// Runs one chunk-loading pass synchronously on the test thread, mirroring
  /// <c>ChunkServerThread.Process</c> calling
  /// <c>ServerSystemSupplyChunks.OnSeparateThreadTick</c> followed by
  /// <c>ServerMain.ProcessMain</c> draining queued <c>OnLoaded</c> callbacks.
  /// </summary>
  public void LoadChunksInline() {
    bool prev = SetChunkDBThreadPaused(true);

    try {
      ServerSystem system = GetServerSystemSupplyChunks();
      system.OnSeparateThreadTick();
      Server.ProcessMainThreadTasks();
    } finally {
      SetChunkDBThreadPaused(prev);
    }
  }

  /// <summary>
  /// Fills every block position inside <paramref name="area"/> with the block
  /// identified by <paramref name="blockCode"/> (for example,
  /// <c>"game:rock-granite"</c> or <c>"game:air"</c>). Uses
  /// <see cref="Cuboidi"/>'s standard half-open bounds
  /// (<c>[MinX, MaxX) × [MinY, MaxY) × [MinZ, MaxZ)</c>, matching
  /// <see cref="Cuboidi.Contains(int, int, int)"/> and
  /// <see cref="Cuboidi.Volume"/>). Automatically loads any unloaded chunk
  /// columns overlapping <paramref name="area"/> synchronously on the test
  /// thread.
  /// </summary>
  /// <param name="area">Half-open block region to fill.</param>
  /// <param name="blockCode">Asset code of the block to place.</param>
  /// <returns>The resolved <see cref="Block"/> placed across
  /// <paramref name="area"/>.</returns>
  public Block FillBlocks(Cuboidi area, string blockCode) {
    ArgumentNullException.ThrowIfNull(area);
    ArgumentException.ThrowIfNullOrWhiteSpace(blockCode);

    Block block = World.GetBlock(new AssetLocation(blockCode)) ??
                  throw new ArgumentException(
                      $"Block '{blockCode}' was not found in the server " +
                          "world. Check the block code and " +
                          "ServerOptions.AllowedBlockFiles.",
                      nameof(blockCode));

    if (area.MinX >= area.MaxX || area.MinY >= area.MaxY ||
        area.MinZ >= area.MaxZ) {
      return block;
    }

    int chunkSize = Api.WorldManager.ChunkSize;
    int minChunkX = (int)Math.Floor((double)area.MinX / chunkSize);
    int maxChunkX = (int)Math.Floor((double)(area.MaxX - 1) / chunkSize);
    int minChunkZ = (int)Math.Floor((double)area.MinZ / chunkSize);
    int maxChunkZ = (int)Math.Floor((double)(area.MaxZ - 1) / chunkSize);

    bool prevPaused = SetChunkDBThreadPaused(true);
    try {
      Api.WorldManager.LoadChunkColumnPriority(minChunkX, minChunkZ, maxChunkX,
                                               maxChunkZ);
      LoadChunksInline();
    } finally {
      SetChunkDBThreadPaused(prevPaused);
    }

    BlockPos pos = new(0);
    for (int x = area.MinX; x < area.MaxX; x++) {
      for (int y = area.MinY; y < area.MaxY; y++) {
        for (int z = area.MinZ; z < area.MaxZ; z++) {
          World.BlockAccessor.SetBlock(block.Id, pos.Set(x, y, z));
        }
      }
    }
    return block;
  }

  public T GetServerSystem<T>() {
    ServerSystem[] systems = Server.Systems;

    foreach (ServerSystem system in systems) {
      if (system is T typed) {
        return typed;
      }
    }
    throw new InvalidOperationException("Server is missing the " +
                                        typeof(T).Name);
  }

  public ServerSystemAutoSaveGame GetServerSystemAutoSaveGame() {
    return GetServerSystem<ServerSystemAutoSaveGame>();
  }

  public FakeServerSystemLoadAndSaveGame GetFakeServerSystemLoadAndSaveGame() {
    return GetServerSystem<FakeServerSystemLoadAndSaveGame>();
  }

  /// <summary>
  /// Runs a full autosave synchronously on the test thread, mirroring
  /// <see cref="ServerSystemAutoSaveGame.OnServerTick"/> calling
  /// <c>DoAutoSave</c> followed by <c>ChunkServerThread.Process</c> calling
  /// <see cref="FakeServerSystemLoadAndSaveGame.OnSeparateThreadTick"/> to
  /// flush dirty chunks to <see cref="FakeGameDbConnection"/>.
  /// </summary>
  public void SaveGameInline() {
    bool prev = SetChunkDBThreadPaused(true);
    try {
      ServerSystemAutoSaveGame autoSystem = GetServerSystemAutoSaveGame();
      autoSystem.DoAutoSave();

      FakeServerSystemLoadAndSaveGame saveSystem =
          GetFakeServerSystemLoadAndSaveGame();
      saveSystem.OnSeparateThreadTick();
    } finally {
      SetChunkDBThreadPaused(prev);
    }
  }
}
