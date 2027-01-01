using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

using Delightful.StoryTest.Extensions;

using OpenTK.Graphics.OpenGL;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;
using Vintagestory.GameContent;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Hosts a real headless Vintage Story <see cref="ClientMain"/> paired
/// with a <see cref="TestServer"/>, exposing <see cref="ICoreClientAPI"/>
/// (<see cref="Api"/>) without a display server or visible window.</para>
///
/// <para>Runs Vintage Story's real <see cref="ClientPlatformWindows"/> (wrapped
/// in <see cref="FakeClientPlatform"/>), client <see cref="ModSystem"/>s (via
/// <see cref="FakeClientSystemModHandler"/>), and GLSL shaders on a headless
/// OpenGL context (<see cref="HeadlessGlContext"/>).</para>
/// </summary>
public class TestClient : IDisposable {
  // Sentinel installed in ScreenManager.Platform after TestClient disposes.
  //
  // VAO (Vintagestory.Client.NoObf.VAO, Vintage Story's MeshRef wrapper around
  // an OpenGL Vertex Array Object and its GPU vertex/index buffers) has a
  // ~VAO() leak-detector finalizer that checks !Disposed &&
  // !ScreenManager.Platform.IsShuttingDown without null-checking
  // ScreenManager.Platform.
  //
  // Even after a clean ClientMain.DestroyGameSession(), undisposed VAOs remain
  // because Vintage Story itself allocates some it never disposes (for example,
  // BlendedTextureManager.rotatedQuads, uploaded in ClientMain's constructor
  // with no Dispose() method), and mods or tests can also drop a MeshRef
  // without disposing it. Real Vintage Story never nulls ScreenManager.Platform
  // on exit (it sets IsShuttingDown = true and terminates the process). In a
  // long-lived test process, setting ScreenManager.Platform = null crashes the
  // GC finalizer thread with an unhandled NullReferenceException when those
  // VAOs finalize, while leaving the real FakeClientPlatform attached would pin
  // the disposed client's AssetManager, logger, and window in memory. This
  // empty IsShuttingDown = true sentinel satisfies ~VAO() while letting the
  // disposed client be garbage-collected.
  private static readonly ClientPlatformAbstract ShuttingDownPlatformSentinel =
      ClientPlatformWindowsExtensions.CreateShuttingDownSentinel();

  // Enforces at most one live TestClient per process because Vintage Story
  // stores client platform, shader handles, index buffer, class registry, and
  // settings in process-wide statics. Preventing overlap also avoids
  // out-of-order disposal corrupting a surviving client's global state.
  private static TestClient s_activeClient;

  private readonly TestServer _server;
  private bool _ownsActiveSlot;
  private bool _initializedClientSettings;
  private HeadlessGlContext _glContext;
  private ClientPlatformWindows _realPlatform;
  private FakeClientPlatform _platform;
  private FakeClientSystemModHandler _modHandler;
  private bool _disposed;

  public ClientMain Client { get; private set; }
  public ICoreClientAPI Api => Client.api;
  public IClientWorldAccessor World => Client;
  public ClientOptions Options { get; }

  public ClientSystem[] Systems {
    get => Client.clientSystems;
  private
    set => Client.clientSystems = value;
  }

  /// <summary>
  /// Gets the <see cref="TestLogger"/> attached to this client (or <c>null</c>
  /// if <see cref="ClientOptions.Logger"/> was replaced with a non-StoryTest
  /// logger).
  /// </summary>
  public TestLogger Logger => Options.Logger as TestLogger;

  /// <summary>
  /// Boots a headless <see cref="ClientMain"/> paired with
  /// <paramref name="server"/>, initializing the headless OpenGL context,
  /// platform, shaders, client engine, allowed client systems, client mods,
  /// server assets, and texture atlases.
  /// </summary>
  /// <param name="server">Active <see cref="TestServer"/> to pair with.</param>
  /// <param name="options">Optional client configuration (defaults to
  /// <c>new ClientOptions()</c>).</param>
  public TestClient(TestServer server, ClientOptions options = null) {
    ArgumentNullException.ThrowIfNull(server);
    ObjectDisposedException.ThrowIf(server.Server.ShuttingDown, server);
    _server = server;
    Options = options ?? new ClientOptions();
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Options.WindowWidth);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Options.WindowHeight);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Options.GuiScale);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
        Options.MaxTextureAtlasSize);

    if (Interlocked.CompareExchange(ref s_activeClient, this, null) != null) {
      throw new InvalidOperationException(
          "Only one TestClient instance may be active at a time in the same " +
          "process because Vintage Story stores client platform, shader, " +
          "class-registry, and settings state in process-wide statics. " +
          "Dispose the existing TestClient before creating another.");
    }
    _ownsActiveSlot = true;

    string vsPath = AddVintageStoryPath.GetValidatedVintageStoryPath();
    try {
      ScreenManager screenManager = SimulateClientProgramStart();
      SimulateScreenManagerStartGame(screenManager);
      ConfigureHeadlessClientMain(server.Options, vsPath);
      LoadAssetsOnlyFromServer();
    } catch {
      Dispose();
      throw;
    }
  }

  // Simulates ClientProgram.Start(): initializes the headless OpenGL window,
  // ClientPlatformWindows, FakeClientPlatform, ScreenManager, default
  // ClientSettings, ScreenManager.Start(), and _platform.Start()
  // (ClientPlatformWindows.Start()) without opening a visible desktop window,
  // calling StartAudio() (OpenAL), or blocking in GameWindow.Run().
  private ScreenManager SimulateClientProgramStart() {
    _glContext =
        new HeadlessGlContext(Options.WindowWidth, Options.WindowHeight);
    // Passing null skips XPlatformInterfaces.GetInterface(), which requires a
    // live X11/Wayland display server. NullLogger only creates <DataPath>/Logs
    // inside TestServerScope's disposable scratch directory.
    _realPlatform = new ClientPlatformWindows(null);
    _realPlatform.ConfigureForHeadless(
        Options.Logger, new Size2i(Options.WindowWidth, Options.WindowHeight),
        _glContext.Window);
    _platform = new FakeClientPlatform(_realPlatform);
    ScreenManager screenManager = new(_platform);
    ResetClientSettings();
    SimulateScreenManagerStart();
    _platform.Start();
    return screenManager;
  }

  // Resets Vintage Story's process-wide ClientSettings.Inst to clean default
  // values plus TestClient's ClientOptions overrides and updates
  // RuntimeEnv.GUIScale (matching static ClientSettings()).
  //
  // The real static ClientSettings() constructor still runs automatically once
  // per process on first access. Because TestServerScope already redirected
  // GamePaths.DataPath (and therefore GamePaths.Config) to an empty scratch
  // folder before TestClient is constructed, static ClientSettings() finds no
  // clientsettings.json on disk unless user code touched ClientSettings before
  // creating TestServer. Clearing every settings map and re-running
  // LoadDefaultValues() isolates repeated TestClient instances from one
  // another, discards any values loaded before TestServer existed, and leaves
  // ClientSettings.IsNewSettingsFile == false (because LoadDefaultValues sets
  // SSAA, which clears isnewfile).
  private void ResetClientSettings() {
    static void ResetSettingsClass<T>(ISettingsClass<T> settingsClass) {
      SettingsClass<T> concrete = (SettingsClass<T>)settingsClass;
      concrete.values.Clear();
      concrete.defaultValue = default;
      concrete.Dirty = false;
      concrete.ShouldTriggerWatchers = true;
    }

    ClientSettings settings = ClientSettings.Inst;
    _initializedClientSettings = true;
    settings.ClearWatchers();
    ResetSettingsClass(settings.String);
    ResetSettingsClass(settings.Strings);
    ResetSettingsClass(settings.Int);
    ResetSettingsClass(settings.Float);
    ResetSettingsClass(settings.Bool);
    ClientSettings.KeyMapping = [];
    ClientSettings.DialogPositions = [];
    settings.LoadDefaultValues();
    settings.OtherDirty = false;

    ClientSettings.GUIScale = Options.GuiScale;
    RuntimeEnv.GUIScale = Options.GuiScale;
    // Short-circuit ClientMain.PlaySoundAt so ActiveSounds does not accumulate
    // when sounds play without an OpenAL backend.
    ClientSettings.SoundLevel = 0;
    ClientSettings.MaxTextureAtlasWidth = Options.MaxTextureAtlasSize;
    ClientSettings.MaxTextureAtlasHeight = Options.MaxTextureAtlasSize;
  }

  // Simulates ScreenManager.Start(): sets RuntimeEnv.MainThreadId and runs
  // stage-1 and stage-2 init synchronously, without creating MainMenuAPI,
  // spawning a background thread for DoGameInitStage1, or starting the
  // infinite DebugDisposeChangeListener polling task.
  //
  // - MainMenuAPI is Vintage Story's stub ICoreClientAPI used only for
  //   main-menu UI (GuiScreenMainRight, GuiScreenLoadingGame, and the version
  //   text texture); many members (IsGamePaused, HideGuis, Ambient,
  //   TesselatorManager, etc.) throw NotImplementedException. Headless tests
  //   skip it and construct a real ClientCoreAPI inside ClientMain instead.
  // - Stage 1 (DoGameInitStage1) normally runs on a background thread to check
  //   for updates over HTTP, call Platform.LoadAssets(), and decode sounds via
  //   LoadSoundsInitial().
  // - Stage 2 (DoGameInitStage2) loads shaders, mouse cursors, the background
  //   music/roots.ogg IntroMusic loop, default hotkeys, hotkey handlers,
  //   ModDbUtil.LoadBlockedModsAsync(), and cached session-key validation.
  private void SimulateScreenManagerStart() {
    RuntimeEnv.MainThreadId = Environment.CurrentManagedThreadId;
    SimulateScreenManagerDoGameInitStage1();
    SimulateScreenManagerDoGameInitStage2();
  }

  // Simulates ScreenManager.DoGameInitStage1(): loads base client assets (via
  // real LoadAssets() using GamePaths.AssetsPath already set by
  // TestServer.SetVSAssetsPath) without checking for updates over HTTP or
  // eagerly decoding sounds in LoadSoundsInitial().
  private void SimulateScreenManagerDoGameInitStage1() {
    _platform.LoadAssets();
  }

  // Simulates ScreenManager.DoGameInitStage2(): compiles GLSL shaders and
  // registers default hotkeys without loading desktop cursors, playing
  // IntroMusic, querying ModDB for blocked mods, or validating a cached
  // session key.
  private static void SimulateScreenManagerDoGameInitStage2() {
    if (!ShaderRegistry.ReloadShaders()) {
      throw new InvalidOperationException(
          "Failed to compile Vintage Story shader programs.");
    }
    ScreenManager.hotkeyManager.RegisterDefaultHotKeys();
  }

  // Simulates ScreenManager.StartGame(): constructs GuiScreenRunningGame
  // (which constructs ClientMain and GameMain's ClassRegistry) and invokes
  // real GuiScreenRunningGame.Start() (which runs ClientMain.Start() and
  // GuiScreenRunningGame.Connect()) without loading
  // GuiScreenConnectingToServer.
  private void SimulateScreenManagerStartGame(ScreenManager screenManager) {
    // Wait for the server's background BuildServerAssetsPacket task to finish
    // while ClientSystemStartup.instance is still null, so it cannot
    // short-circuit packets directly into ClientSystemStartup via
    // DummyNetConnection.
    _server.WaitForServerAssetsPacket();

    HeadlessRunningGameScreen screen = new(screenManager);
    Client = screen.RunningGame;

    // Calls Vintage Story's real GuiScreenRunningGame.Start() ->
    // ClientMain.Start() + GuiScreenRunningGame.Connect(). Passing
    // singleplayer: false avoids starting a singleplayer server/DummyNetwork;
    // TcpNetClient() and UdpNetClient() only allocate managed buffers without
    // opening OS sockets until ClientMain.Connect() (which TestClient never
    // calls).
    screen.Start(singleplayer: false, serverargs: null,
                 connectData: new ServerConnectData());
  }

  // Adapts ClientMain immediately after real GuiScreenRunningGame.Start()
  // (ClientMain.Start() + GuiScreenRunningGame.Connect()): stops and joins the
  // 8 idle background ClientThread workers, swaps the unconnected
  // TcpNetClient/UdpNetClient for loopback transport, re-freezes the
  // deterministic clock and RNG, stubs out GeneralPacketHandler's ping handler,
  // substitutes FakeClientSystemModHandler via MaybeReplaceClientSystem,
  // filters Client.clientSystems via ClientOptions.AllowSystems / DenySystems
  // (mirroring TestServer.OnBeginInitialization), and unregisters/disposes
  // excluded systems' tick listeners and renderers.
  private void ConfigureHeadlessClientMain(ServerOptions serverOptions,
                                           string vsPath) {
    // Stop and join all 8 background ClientThread OS threads spawned inline by
    // ClientMain.Start() (all 8 are idle no-ops before connect/world load;
    // TcpNetClient.ReadMessage() returns null while unconnected).
    Client.ClientThreadsCts.Cancel();
    foreach (Thread thread in Client.ClientThreads) {
      if (thread.IsAlive) {
        thread.Join(1000);
      }
    }
    Client.ClientThreads.Clear();
    Client.ClientThreadsCts.Dispose();
    Client.ClientThreadsCts = new CancellationTokenSource();

    // Replace the unconnected TcpNetClient / UdpNetClient installed by
    // GuiScreenRunningGame.Connect() with in-memory loopback transport
    // (disposing UdpNetClient's CancellationTokenSource first). Route
    // SendPlayerPositionPacket() over TCP loopback (matching
    // ConnectedClient.FallBackToTcp on TestServer) so position and crouch
    // state reach the server instead of NoopUdpNetClient.
    Client.MainNetClient?.Dispose();
    Client.UdpNetClient?.Dispose();
    Client.MainNetClient = new MockNetClient(new MockNetConnection());
    Client.UdpNetClient = new NoopUdpNetClient();
    Client.FallBackToTcp = true;

    // ClientMain.Start() starts Platform.uptimeStopWatch and seeds rand from
    // Environment.TickCount; re-freeze both for deterministic tests.
    _realPlatform.UptimeStopwatch.Reset();
    Client.rand.Dispose();
    Client.rand = new ThreadLocal<Random>(() => new Random(12345));

    // Stub out GeneralPacketHandler's ping handler because MockNetConnection
    // already replies synchronously to server pings (avoiding duplicate
    // PingReply packets when stepping ticks).
    Client.PacketHandlers[Packet_ServerIdEnum.Ping] =
        _ => {};

    ClientSystem[] originalSystems = Systems;
    List<ClientSystem> newSystems = [];
    HashSet<object> excludedTargets = new(ReferenceEqualityComparer.Instance);
    bool excludeOit = false;
    for (int i = 0; i < originalSystems.Length; ++i) {
      MaybeReplaceClientSystem(serverOptions, vsPath, ref originalSystems[i]);
      ClientSystem system = originalSystems[i];
      if (Options.IsClientSystemAllowed(system.GetType())) {
        newSystems.Add(system);
        if (system is SystemSoundEngine) {
          // Keep SystemSoundEngine so its real OnBlockTexturesLoaded() loads
          // sounds/soundconfig.json, while unregistering its reverb-scanning
          // tick listeners (TyronThreadPool scanReverbnessOffthread) and
          // Before audio-listener renderer below.
          excludedTargets.Add(system);
        }
      } else {
        excludedTargets.Add(system);
        if (system is SystemMusicEngine) {
          // Cancel MusicEngineCts before removing SystemMusicEngine so
          // ClientSystemStartup.StartSlowLoadingMusicAndSounds() (which calls
          // Client.MusicEngine.Initialise_SeparateThread() without a null
          // check) starts a trackLoader that exits immediately on the
          // cancelled token without decoding audio. Keep Client.MusicEngine
          // non-null until Dispose() so StartSlowLoadingMusicAndSounds() does
          // not throw.
          Client.MusicEngineCts?.Cancel();
          Client.eventManager.TrackStarter = null;
          Client.eventManager.TrackStarterLoaded = null;
          Client.eventManager.CurrentTrackSupplier = null;
        } else if (system is SystemRenderDecals) {
          Client.decalSystem = null;
        } else if (system is SystemRenderOITLayers) {
          excludeOit = true;
        }
        system.Dispose(Client);
      }
    }

    Systems = [..newSystems];
    Client.eventManager.RemoveGameTickListenersForTargets(excludedTargets);
    foreach (List<RenderHandler> stageRenderers in Client.eventManager
                 .renderersByStage) {
      stageRenderers.RemoveAll(
          rh => IsExcludedRenderer(rh.Renderer, excludedTargets, excludeOit));
    }
  }

  private void MaybeReplaceClientSystem(ServerOptions serverOptions,
                                        string vsPath,
                                        ref ClientSystem clientSystem) {
    if (clientSystem.GetType() == typeof(SystemModHandler)) {
      clientSystem.Dispose(Client);
      _modHandler = new FakeClientSystemModHandler(Client, serverOptions,
                                                   Options, vsPath);
      Client.modHandler = _modHandler;
      clientSystem = _modHandler;
    }
  }

  // In a live connection, ClientSystemStartup drives asset loading from
  // ServerIdentification, LevelDataChunk(100%), WorldMetaData, and
  // ServerAssets, while ServerReady runs sound cataloging and
  // ModRunPhase.Normal (StartClientSide). Because this client does not connect
  // a player or receive ServerReady, feed those packets directly into
  // ClientSystemStartup's real packet handlers so HandleServerAssets_Initial()
  // loads all three texture atlases, colormaps, and block/item meshes
  // unmodified.
  private void LoadAssetsOnlyFromServer() {
    // Runs HandleServerIdent() -> FakeClientSystemModHandler.
    // OnServerIdentificationReceived() and AfterAssetsLoaded(), loading client
    // mods (StartPre, Start, external assets) and marking client assets ready
    // for shape loading.
    Client.PacketHandlers[Packet_ServerIdEnum.ServerIdentification](
        _server.Server.CreatePacketIdentification(
            controlServerPrivilege: false));
    // Indexes sound asset paths synchronously in ScreenManager.soundAudioData;
    // passing null omits the StartSlowLoadingSoundsWhenReady callback that
    // would decode .ogg files on a background thread.
    ScreenManager.CatalogSounds(null);
    // Runs ModSystem.StartClientSide (normally called by HandleServerReady()
    // before SendRequestJoin()).
    _modHandler?.RunModPhase(ModRunPhase.Normal);
    // ClientSystemStartup.FinishAssetLoadingIfUnfinished() waits for two
    // independent events before finalizing startup (running
    // OnBlockTexturesLoaded(), OnLoadedNative(), and setting
    // BlocksReceivedAndLoaded = true): map loading reaching 100%
    // (LevelDataChunk with PercentComplete == 100) and ServerAssets finishing
    // decoding. Because assets-only mode does not stream map chunks, send a
    // synthetic 100% LevelDataChunk to satisfy the map-loading half so
    // finishing ServerAssets triggers finalization.
    Client.PacketHandlers[Packet_ServerIdEnum.LevelDataChunk](
        new Packet_Server { Id = Packet_ServerIdEnum.LevelDataChunk,
                            LevelDataChunk = new Packet_ServerLevelProgress {
                              PercentComplete = 100
                            } });
    // Initializes Client.WorldMap light levels, hue/saturation tables, sea
    // level, and world config before server assets decode.
    Client.PacketHandlers[Packet_ServerIdEnum.WorldMetaData](
        _server.Server.WorldMetaDataPacket());
    // Triggers real ClientSystemStartup.HandleServerAssets() ->
    // HandleServerAssets_Initial() to decode blocks/items/entities and build
    // BlockAtlasManager, ItemAtlasManager, EntityAtlasManager, colormaps, and
    // block/item meshes.
    Client.PacketHandlers[Packet_ServerIdEnum.ServerAssets](
        _server.GetServerAssetsServerPacket());
    WaitForRealAssetLoading();
    Client.InWorldStopwatch.Stop();
  }

  // Pumps ClientMain.ExecuteMainThreadTasks (matching
  // GuiScreenConnectingToServer.RenderToDefaultFramebuffer) until Vintage
  // Story's real ClientSystemStartup.HandleServerAssets_Initial() pipeline has
  // finished all three texture atlases and block/item tessellation.
  private void WaitForRealAssetLoading() {
    bool loaded = RunMainTasksUntil(
        60000, () => Client.BlocksReceivedAndLoaded &&
                     Client.BlockAtlasManager.UnknownTexturePos != null &&
                     Client.ItemAtlasManager.UnknownTexturePos != null &&
                     Client.EntityAtlasManager.UnknownTexturePos != null &&
                     Client.TesselatorManager.itemModelRefsInventory != null &&
                     Client.GameLaunchTasks.Count == 0 &&
                     !HasActiveClientStartupPoolTasks());
    if (loaded) {
      // HandleServerAssets_Initial() spawns three dedicated atlas-collection
      // threads, and StartSlowLoadingMusicAndSounds() starts
      // SystemMusicEngine's background threads (which exit immediately on the
      // cancelled MusicEngineCts when SystemMusicEngine is excluded). Join
      // them so no startup OS thread is still unwinding when the constructor
      // returns.
      Client.CsStartup.JoinCollectionThreads();
      Client.MusicEngine?.JoinThreads();
      return;
    }

    throw new InvalidOperationException(
        "TestClient timed out waiting for real ClientSystemStartup asset " +
        "loading to complete " +
        $"(BlocksReceivedAndLoaded={Client.BlocksReceivedAndLoaded}, " +
        $"BlockAtlas={Client.BlockAtlasManager.UnknownTexturePos != null}, " +
        $"ItemAtlas={Client.ItemAtlasManager.UnknownTexturePos != null}, " +
        $"EntityAtlas={Client.EntityAtlasManager.UnknownTexturePos != null}, " +
        $"ItemMeshes={Client.TesselatorManager.itemModelRefsInventory != null}, " +
        $"GameLaunchTasks={Client.GameLaunchTasks.Count}).\n" +
        $"Client logs:\n{Logger?.FormatCapturedLogs()}");
  }

  private static bool HasActiveClientStartupPoolTasks() {
    foreach (string taskName in TyronThreadPool.Inst.RunningTasks.Values) {
      if (taskName is
          "ReloadExternalAssets_Async" or "HandleServerAssets_Step1" or
          "LoadColorMapsAndCatalogSoundsIfSingleplayer" or
          "TesselateBlocks_Async" or "TesselateBlocksForInventory_ASync" or
          "Lang.InitialiseSearch" ||
          taskName.StartsWith("FinaliseTextureAtlas_StageB_",
                              StringComparison.Ordinal) ||
          taskName.StartsWith("FinaliseTextureAtlas_StageC_",
                              StringComparison.Ordinal)) {
        return true;
      }
    }
    return false;
  }

  /// <summary>
  /// Keeps draining <c>ClientMain.ExecuteMainThreadTasks</c> (normally called
  /// each frame by <c>ClientMain.MainGameLoop</c>) with the headless OpenGL
  /// context current until <paramref name="cond"/> becomes true or
  /// <paramref name="timeoutMillis"/> elapses.
  /// </summary>
  /// <param name="timeoutMillis">Maximum time to wait in milliseconds.</param>
  /// <param name="cond">Condition checked between main-thread task drains.
  /// </param>
  /// <returns><c>true</c> if <paramref name="cond"/> became true before the
  /// timeout; otherwise <c>false</c>.</returns>
  public bool RunMainTasksUntil(int timeoutMillis, Func<bool> cond) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentOutOfRangeException.ThrowIfNegative(timeoutMillis);
    ArgumentNullException.ThrowIfNull(cond);

    _glContext.MakeCurrent();
    Stopwatch watch = Stopwatch.StartNew();
    while (true) {
      if (cond()) {
        return true;
      }
      if (watch.ElapsedMilliseconds >= timeoutMillis) {
        return false;
      }
      int launchTasksBefore = Client.GameLaunchTasks.Count;
      Client.ExecuteMainThreadTasks(0f);
      if (launchTasksBefore == 0 && !cond()) {
        Thread.Sleep(1);
      }
    }
  }

  private static bool IsExcludedRenderer(IRenderer renderer,
                                         HashSet<object> excludedTargets,
                                         bool excludeOit) {
    if (renderer == null) {
      return false;
    }
    if (excludedTargets.Contains(renderer)) {
      return true;
    }
    if (renderer is DummyRenderer dummy && dummy.action?.Target != null &&
        excludedTargets.Contains(dummy.action.Target)) {
      return true;
    }
    return excludeOit &&
           renderer is SystemRenderOITLayers.BeforeOIT or
               SystemRenderOITLayers.AfterOIT;
  }

  /// <summary>
  /// Shuts down and disposes <see cref="Client"/> via Vintage Story's real
  /// <c>DestroyGameSession</c>, frees process-level GPU resources, resets
  /// client-only statics, and releases the active-client slot.
  /// </summary>
  public void Dispose() {
    if (_disposed) {
      return;
    }
    _disposed = true;

    try {
      _glContext?.MakeCurrent();

      if (Client != null) {
        // GuiManager.Dispose() only disposes LoadedGuis; dispose any temporary
        // dialogs opened without registering in LoadedGuis (such as
        // GuiDialogBlockEntityInventory).
        if (Client.api?.Gui != null) {
          foreach (GuiDialog dialog in Client.api.Gui.OpenedGuis.ToArray()) {
            if (dialog != null && !Client.api.Gui.LoadedGuis.Contains(dialog)) {
              dialog.Dispose();
            }
          }
        }
        // Guard against partial-constructor failure before Client.Start() ran.
        Client.ClientThreadsCts ??= new CancellationTokenSource();
        Client.clientSystems ??= [];
        CachingCollisionTester savedCollisionTester =
            PhysicsCollisionTesterAccessor.CollisionTester;
        try {
          // Calls Vintage Story's real ClientMain.DestroyGameSession() ->
          // ClientMain.Dispose() to trigger LeaveWorld/LeftWorld and dispose
          // all client systems, texturesByLocation, block/item callbacks,
          // atlases, tesselator, world map, network clients, and external
          // assets.
          Client.DestroyGameSession(gotDisconnected: false,
                                    EnumExitMode.SoftExit);
        } finally {
          // ClientMain.Dispose() clears [ThreadStatic]
          // PhysicsBehaviorBase.collisionTester, which is shared on this
          // thread with a still-running TestServer (ServerMain runs
          // ReducedServerThreads physics inline on the test thread).
          PhysicsCollisionTesterAccessor.CollisionTester = savedCollisionTester;
        }
        // Join any atlas-collection or music threads that may still be
        // unwinding if startup failed or timed out mid-asset-load.
        Client.CsStartup?.JoinCollectionThreads();
        Client.MusicEngine?.JoinThreads();
      } else if (_platform?.AssetManager != null) {
        // Only reached if TestClient's constructor throws after Stage 1
        // (_platform.LoadAssets()) and before Client is constructed (for
        // example, if shader compilation, _platform.Start(), or
        // GuiScreenRunningGame's constructor fails). Once Client exists,
        // ClientMain.Dispose() unloads external assets itself.
        _platform.AssetManager.UnloadExternalAssets(Options.Logger);
        _platform.AssetManager.CustomModOrigins.Clear();
      }

      _platform?.IsShuttingDown = true;

      // Process-level GPU cleanup owned by ClientProgram/ScreenManager rather
      // than ClientMain.Dispose().
      ShaderRegistryExtensions.DisposeAllShaderPrograms();
      ClientPlatformAbstract.DisposeIndexBuffer();
      if (_realPlatform != null) {
        if (_realPlatform.FrameBuffers != null) {
          _realPlatform.DisposeFrameBuffers(_realPlatform.FrameBuffers);
        }
        if (_realPlatform.PixelPackBuffer != null) {
          foreach (ClientPlatformWindows.GLBuffer buffer in _realPlatform
                       .PixelPackBuffer) {
            if (buffer != null && buffer.BufferId != 0) {
              GL.DeleteBuffer(buffer.BufferId);
              buffer.BufferId = 0;
            }
          }
        }
        _realPlatform.ScreenQuad?.Dispose();
      }
      _glContext?.Dispose();
    } finally {
      // Reset client-only process globals.
      if (_initializedClientSettings) {
        ClientSettings.Inst.ClearWatchers();
      }
      RuntimeEnv.GUIScale = 1f;
      RuntimeEnv.MainThreadId = 0;
      ScreenManager.Platform = ShuttingDownPlatformSentinel;
      ScreenManager.hotkeyManager = null;
      ScreenManager.FrameProfiler = null;
      ScreenManager.soundAudioData.Clear();
      ClientSystemStartup.instance = null;
      CompositeTexture.basicTexturesCache = null;
      CompositeTexture.wildcardsCache = null;
      Client?.TesselatorManager?.ThreadDispose();
      Options.Logger?.ClearWatchers();
      if (_ownsActiveSlot) {
        _ownsActiveSlot = false;
        _ = Interlocked.CompareExchange(ref s_activeClient, null, this);
      }
    }
    GC.SuppressFinalize(this);
  }

  // Accesses protected-internal [ThreadStatic]
  // PhysicsBehaviorBase.collisionTester without reflection so TestClient can
  // preserve the server's collision tester across ClientMain.Dispose().
  private abstract class PhysicsCollisionTesterAccessor(Entity entity)
      : PhysicsBehaviorBase
  (entity) {
    internal static CachingCollisionTester CollisionTester {
      get => collisionTester;
      set => collisionTester = value;
    }
  }

  // Subclasses GuiScreenRunningGame to swallow "maploaded", which otherwise
  // calls GuiScreenRunningGame.handOverRenderingToRunningGame() (activating
  // main-menu screen handoff and IntroMusic fade), and immediately clears
  // static ClientSystemStartup.instance set by the base constructor.
  private class HeadlessRunningGameScreen : GuiScreenRunningGame {
    public HeadlessRunningGameScreen(ScreenManager screenManager)
        : base(screenManager, null) {
      // Base constructor (GuiScreenRunningGame -> ClientMain..ctor ->
      // ClientSystemStartup..ctor) sets static ClientSystemStartup.instance =
      // this. Clear it immediately: it is only used by DummyNetConnection's
      // single-player direct-packet bypass, and leaving it set lets a later
      // server's BuildServerAssetsPacket hijack this client.
      ClientSystemStartup.instance = null;
    }

    // Vintage Story only calls OnEvent("maploaded", ...) from
    // ClientMain.OnOwnPlayerDataReceived() at the end of a live player join
    // (after platform init, ClientMain.Start(), mod loading, asset decoding,
    // and atlas building finish — and never in Tier 1 assets-only mode), so
    // startup init cannot move here. Overriding swallows "maploaded" to prevent
    // handOverRenderingToRunningGame() from calling ScreenManager.LoadScreen,
    // fading IntroMusic, and enqueueing onto ScreenManager's unpumped
    // main-thread task queue.
    public override bool OnEvent(string eventCode, object arg) => true;
  }
}
