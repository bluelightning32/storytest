using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

using Delightful.StoryTest.Extensions;

using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Hosts a real Vintage Story <see cref="ServerMain"/> inside a .NET unit
/// test process, mirroring the startup, main loop, and shutdown orchestration
/// normally performed by <c>ServerProgram</c> and <c>ServerMain</c>.</para>
///
/// <para>Wherever Vintage Story already encapsulates behavior in a
/// <see cref="ServerSystem"/> or interface, <see cref="TestServer"/> installs a
/// fake subsystem (<see cref="FakeServerSystemHeartbeat"/>,
/// <see cref="FakeServerSystemModHandler"/>,
/// <see cref="FakeServerSystemLoadConfig"/>,
/// <see cref="FakeServerSystemLoadAndSaveGame"/>,
/// <see cref="FakeGameDbConnection"/>). Only process-level bootstrap/teardown
/// steps that happen outside <see cref="ServerSystem"/> hooks (or that sleep
/// on wall-clock time in real <c>ServerMain</c>) live directly in this
/// class.</para>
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

  private bool _disposed;

  public TestServer() : this(new ServerOptions()) {}

  public TestServer(ServerOptions options) {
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
      //
      // WaitOnBuildServerAssetsPacket() alone is not enough when
      // isDedicatedServer is false: it returns as soon as
      // serverAssetsPacket.packet is assigned, before
      // BuildServerAssetsPacket finishes CreatePacketIdentification and
      // Logger.VerboseDebug. Poll TyronThreadPool.Inst.RunningTasks until
      // "serverassetspacket" finishes running.
      Server.WaitOnBuildServerAssetsPacket();
      Stopwatch packetWait = Stopwatch.StartNew();
      while (packetWait.ElapsedMilliseconds < 5000 &&
             TyronThreadPool.Inst.RunningTasks.Values.Contains(
                 "serverassetspacket")) {
        Thread.Sleep(1);
      }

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

      // Mirrors ServerMain.Stop entering Exit so Server.DidExit() becomes true.
      Server.EnterRunPhase(EnumServerRunPhase.Exit);

      // Mirrors ServerProgram.Main calling server.Dispose() after Stop().
      Server.Dispose();
    } finally {
      TestServerScope.Instance.Release(this);
    }
    GC.SuppressFinalize(this);
  }

  public ServerPlayer GetOrAddPlayer(string name, string uid) {
    if (Server.PlayersByUid.TryGetValue(uid, out ServerPlayer player)) {
      return player;
    }
    ServerWorldPlayerData fakeData = ServerWorldPlayerData.CreateNew(name, uid);
    player = new(Server, fakeData);
    ConnectedClient client =
        new(1) { Player = player, FallbackPlayerName = name };

    FieldInfo clientField = player.GetType().GetField(
        "client", BindingFlags.Instance | BindingFlags.NonPublic);
    clientField.SetValue(player, client);
    Server.PlayersByUid.Add(uid, player);
    return player;
  }

  /// <summary>
  /// Sets GamePaths.AssetsPath to the correct VS location. This path is only
  /// for the Vintage Story assets. It does not include any mod assets.
  /// </summary>
  /// <param name="vsPath">Location where Vintage Story is installed</param>
  static private void SetVSAssetsPath(string vsPath) {
    // When Vintage Story starts up normally, AssetsPath is set based
    // AppDomain.CurrentDomain.BaseDirectory. However, in a test environment,
    // that directory instead points to the test location.
    // AppDomain.CurrentDomain.BaseDirectory can be temporarily overwritten, but
    // GamePaths sets AssetsPath using a static constructor. So there's no good
    // opportunity to temporarily override it. So instead the variable must be
    // set using reflection.
    PropertyInfo assetsPathProp = typeof(GamePaths).GetProperty("AssetsPath");
    assetsPathProp.GetSetMethod(true).Invoke(null,
                                             [Path.Combine(vsPath, "assets")]);
  }

  /// <summary>
  /// This simulates ServerMain.Launch, but performs a subset of the
  /// functionality.
  /// </summary>
  /// <param name="vsPath"></param>
  private void FakeLaunch(string vsPath) {
    FakeServerSystemHeartbeat heartBeat =
        FakeServerSystemHeartbeat.Install(Server);
    heartBeat.BeginInitialization += () => OnBeginInitialization(vsPath);

    Server.Launch();

    // ServerMain.Launch() starts Server.totalUnpausedTime so real wall-clock
    // time advances ElapsedMilliseconds on a live server. Stop it once launch
    // finishes so ElapsedMilliseconds stays frozen between calls and advances
    // by exact simulated milliseconds only when tests call StepTicks().
    Server.totalUnpausedTime.Stop();
  }

  private void OnBeginInitialization(string vsPath) {
    ServerSystem[] originalSystems = Systems;
    List<ServerSystem> newSystems = [];
    bool hasRelight = false;
    for (int i = 0; i < originalSystems.Length; ++i) {
      MaybeReplaceServerSystem(vsPath, ref originalSystems[i]);
      if (Options.IsServerSystemAllowed(originalSystems[i].GetType())) {
        newSystems.Add(originalSystems[i]);
        if (originalSystems[i] is ServerSystemRelight) {
          hasRelight = true;
        }
      } else {
        // OnInitialize is called while ServerMain.EnterRunPhase is in the
        // middle of calling OnBeginInitialization on every system.
        // EnterRunPhase saves the list of systems before iterating through
        // them. So to prevent the remaining systems from getting
        // OnBeginInitialization called, replace all of the entries with no-op
        // systems. To prevent the systems from getting called on the next
        // phase, replace the array.
        originalSystems[i] = new NoOpServerSystem(Server);
      }
    }
    Systems = [..newSystems];
    if (!hasRelight) {
      // The relight thread will stop the server if the ServerSystemRelight is
      // not present. So remove the relight thread.
      int removed = Server.Serverthreads.RemoveAll(
          (Thread thread) => thread.Name == "Relight");
      Debug.Assert(removed == 1);
      removed = Server.ServerThreadLoops.RemoveAll(
          (ServerThread thread) => thread.serversystems.Any(
              (ServerSystem system) => system is ServerSystemRelight));
      Debug.Assert(removed == 1);
    }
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
      // ServerSystemLoadAndSaveGame is a VS internal class, which is not
      // accessible in this context. So the type name was checked isntead.
      FakeServerSystemLoadAndSaveGame fakeSystem = new(serverSystem);
      serverSystem = fakeSystem;
    }
  }

  private void OnLoadAssetsDone() {
    ServerCoreAPI api = (ServerCoreAPI)Server.Api;
    // OnLoadedNative is usually called by ServerSystemBlockSimulation, but this
    // simplified server does not start that.
    foreach (Item item in Server.World.Items) {
      item.OnLoadedNative(api);
    }
    foreach (Block block in Server.World.Blocks) {
      block.OnLoadedNative(api);
    }

    IAsset sunlight =
        Server.AssetManager.Get("textures/environment/sunlight.png");
    GameCalendar calendar = new(sunlight, 0, 1L);
    Server.GameWorldCalendar = calendar;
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
  /// Keeps running the main thread tasks until a condition is true.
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
  /// Pauses or unpauses the thread that loads and generates chunks.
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

  public void LoadChunksInline() {
    bool prev = SetChunkDBThreadPaused(true);

    try {
      ServerSystem system = GetServerSystemSupplyChunks();
      // The supply chunks system processes the chunk loading queues inside
      // OnSeparateThreadTick.
      system.OnSeparateThreadTick();
      // The generated chunks may have queued main thread callbacks. Run
      // them.
      Server.ProcessMainThreadTasks();
    } finally {
      SetChunkDBThreadPaused(prev);
    }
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