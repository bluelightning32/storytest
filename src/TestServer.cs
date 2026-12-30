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
      // GamePaths.Logs points to a directory relative to the application base.
      // Even the NullLogger tries to archive old log files in the log
      // directory. So the directory must be created first.
      Directory.CreateDirectory(GamePaths.Logs);

      ServerMain.Logger = options.Logger;

      string[] rawArgs = [];
      ServerProgramArgs programArgs = new();
      Server = new(options.ServerArgs, rawArgs, programArgs,
                   false) {// This would normally be set by ServerProgram.Main.
                           exitState = new GameExitState(),
                           ReducedServerThreads = true
      };

      FakeMain(vsPath);

      FakeLaunch(vsPath);
    } catch {
      TestServerScope.Instance.Release(this);
      throw;
    }
  }

  /// <summary>
  /// Simulates ServerProgram.Main
  /// </summary>
  /// <param name="vsPath"></param>
  /// <returns></returns>
  private void FakeMain(string vsPath) {
    TyronThreadPool.Inst.Logger = Options.Logger;
    Lang.PreLoad(Options.Logger, Path.Combine(vsPath, "assets"));
  }

  public void Dispose() {
    if (_disposed) {
      return;
    }
    _disposed = true;

    try {
      // ServerMain schedules BuildServerAssetsPacket on TyronThreadPool. The
      // ServerMain Dispose method does not wait for the task to finish, and it
      // nulls out the Logger field. When BuildServerAssetsPacket runs, it can
      // try to access the null logger and throw an exception. To workaround
      // this, wait for BuildServerAssetsPacket to finish before tearing down
      // the server.
      WaitOnBuildServerAssetsPacket();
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
    FieldInfo gameWorldCalendarField = Server.GetType().GetField(
        "GameWorldCalendar", BindingFlags.Instance | BindingFlags.NonPublic);
    GameCalendar calendar = new(sunlight, 0, 1L);
    gameWorldCalendarField.SetValue(Server, calendar);
  }

  private void WaitOnBuildServerAssetsPacket() {
    MethodInfo methodInfo =
        typeof(ServerMain)
            .GetMethod("WaitOnBuildServerAssetsPacket",
                       BindingFlags.Instance | BindingFlags.NonPublic);
    methodInfo.Invoke(Server, []);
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
    throw new InvalidOperationException("Server is missing the " + nameof(T));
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