using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

using Delightful.StoryTest.Extensions;

using OpenTK.Graphics.OpenGL;

using SkiaSharp;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;
using Vintagestory.GameContent;
using Vintagestory.Server;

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
  // Even after a clean ClientMain.DestroyGameSession(), undisposed VAOs can
  // remain whenever a mod, test, partial-startup failure, or engine code path
  // drops a MeshRef without disposing it. Real Vintage Story never nulls
  // ScreenManager.Platform on exit (it sets IsShuttingDown = true and
  // terminates the process). In a long-lived test process, setting
  // ScreenManager.Platform = null crashes the GC finalizer thread with an
  // unhandled NullReferenceException when those VAOs finalize, while leaving
  // the real FakeClientPlatform attached would pin the disposed client's
  // AssetManager, logger, and window in memory. This empty IsShuttingDown =
  // true sentinel satisfies ~VAO() while letting the disposed client be
  // garbage-collected.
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
  private SystemRenderEntities _renderEntities;
  private SystemMouseInWorldInteractions _mouseInWorld;
  private Action<GuiDialog> _onDialogOpenedHandler;
  private Action<GuiDialog> _onDialogClosedHandler;
  private bool _disposed;

  public ClientMain Client { get; private set; }
  public ICoreClientAPI Api => Client.api;
  public IClientWorldAccessor World => Client;
  public ClientOptions Options { get; }

  /// <summary>
  /// Gets the connected <see cref="Vintagestory.Server.ServerPlayer"/> when
  /// running in loopback mode, or <c>null</c> in assets-only mode.
  /// </summary>
  public ServerPlayer ServerPlayer { get; private set; }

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
  /// Raised whenever a <see cref="GuiDialog"/> opens on this client.
  /// </summary>
  public event Action<GuiDialog> DialogOpened;

  /// <summary>
  /// Raised whenever a <see cref="GuiDialog"/> closes on this client.
  /// </summary>
  public event Action<GuiDialog> DialogClosed;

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

    bool connectPlayer =
        Options.ConnectPlayer ?? server.SupportsConnectedClient();
    if (connectPlayer && !server.SupportsConnectedClient()) {
      throw new InvalidOperationException(
          "Cannot connect a player when ClientOptions.ConnectPlayer is true " +
          "against a server without ServerSystemSupplyChunks and " +
          "ServerSystemEntitySimulation (such as ServerOptions.AssetsOnly()).");
    }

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
      MockNetConnection connection = new();
      ConfigureHeadlessClientMain(server.Options, vsPath, connection);
      if (connectPlayer) {
        SimulateGuiScreenConnectingToServer(connection);
      } else {
        LoadAssetsOnlyFromServer();
      }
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

    // ClientPlatformWindows normally populates DPI scales from the OS monitor;
    // headless startup skips that probe, and leaving them at 0 causes
    // divide-by-zero in GUI scaling and map layout.
    RuntimeEnv.DPIHScale = 1f;
    RuntimeEnv.DPIVScale = 1f;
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

  // Simulates ScreenManager.DoGameInitStage2(): compiles GLSL shaders,
  // registers default hotkeys, and simulates offline login without loading
  // desktop cursors, playing IntroMusic, querying ModDB for blocked mods, or
  // validating a cached session key.
  private void SimulateScreenManagerDoGameInitStage2() {
    if (!ShaderRegistry.ReloadShaders()) {
      throw new InvalidOperationException(
          "Failed to compile Vintage Story shader programs.");
    }
    ScreenManager.hotkeyManager.RegisterDefaultHotKeys();
    SimulateSessionManagerDoLogin();
  }

  // Simulates SessionManager.DoLogin() populating ClientSettings.PlayerUID and
  // ClientSettings.PlayerName without contacting Vintage Story's auth server.
  // GeneralPacketHandler matches PlayerUID to identify this client's local
  // player during join.
  private void SimulateSessionManagerDoLogin() {
    ClientSettings.PlayerUID = Options.PlayerUid;
    ClientSettings.PlayerName = Options.PlayerName;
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
  // (mirroring TestServer.OnBeginInitialization), unregisters/disposes excluded
  // systems' tick listeners and renderers, installs headless startup handlers,
  // and wires StoryTest's dialog events.
  private void ConfigureHeadlessClientMain(ServerOptions serverOptions,
                                           string vsPath,
                                           MockNetConnection connection) {
    // Stop and join all 8 background ClientThread OS threads spawned inline by
    // ClientMain.Start() (all 8 are idle no-ops before connect/world load;
    // TcpNetClient.TryReadMessage() returns false while unconnected).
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
    Client.MainNetClient = new MockNetClient(connection);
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
    for (int i = 0; i < originalSystems.Length; ++i) {
      MaybeReplaceClientSystem(serverOptions, vsPath, ref originalSystems[i]);
      ClientSystem system = originalSystems[i];
      if (Options.IsClientSystemAllowed(system.GetType())) {
        newSystems.Add(system);
        if (system is SystemSoundEngine) {
          // Keep SystemSoundEngine so its real OnBlockTexturesLoaded() loads
          // sounds/soundconfig.json, while unregistering its tick listeners
          // (active-sound updates, reverb room scanning, and OpenAL audio
          // device polling) and its EnumRenderStage.Before renderer (which
          // updates the 3D audio listener position each frame) below.
          excludedTargets.Add(system);
        } else if (system is SystemRenderEntities renderEntities) {
          _renderEntities = renderEntities;
        } else if (system is SystemMouseInWorldInteractions mouseInWorld) {
          _mouseInWorld = mouseInWorld;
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
        }
        system.Dispose(Client);
      }
    }

    Systems = [..newSystems];
    Client.eventManager.RemoveGameTickListenersForTargets(excludedTargets);
    foreach (List<RenderHandler> stageRenderers in Client.eventManager
                 .renderersByStage) {
      stageRenderers.RemoveAll(
          rh => IsExcludedRenderer(rh.Renderer, excludedTargets));
    }

    InstallHeadlessStartupHandlers();

    _onDialogOpenedHandler = dialog => DialogOpened?.Invoke(dialog);
    _onDialogClosedHandler = dialog => DialogClosed?.Invoke(dialog);
    Client.eventManager.OnDialogOpened.Add(_onDialogOpenedHandler);
    Client.eventManager.OnDialogClosed.Add(_onDialogClosedHandler);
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
    WaitForRealAssetLoading(waitForSpawn: false);
    Client.InWorldStopwatch.Stop();
  }

  // Simulates GuiScreenConnectingToServer (connectToGameServer() and its
  // RenderToDefaultFramebuffer() handshake loop): connects this client to
  // TestServer over the in-memory MockNetConnection instead of calling
  // ClientMain.Connect() over OS sockets, optionally marks character creation
  // complete, and pumps ticks until assets decode, the player spawns, and
  // initial chunks arrive.
  private void
  SimulateGuiScreenConnectingToServer(MockNetConnection connection) {
    if (Options.SkipCharacterCreation) {
      // Set the "createCharacter" moddata flag checked by
      // CharacterSystem.Event_PlayerJoinServer before joining so it sends
      // DidSelect = true instead of opening GuiDialogCreateCharacter and
      // pausing the game.
      ServerPlayer existingOrNew =
          _server.GetOrAddPlayer(Options.PlayerName, Options.PlayerUid);
      if (existingOrNew.GetModdata("createCharacter") == null) {
        existingOrNew.SetModdata("createCharacter",
                                 SerializerUtil.Serialize(true));
      }
    }
    ServerPlayer =
        _server.ConnectClientPlayer(Options.PlayerName, Options.PlayerUid,
                                    Options.SpawnPosition, connection);
    CompleteHandshake();
  }

  // Wraps three ClientSystemStartup packet handlers while leaving
  // HandleServerIdent, HandleLevelInitialize, HandleLevelDataChunk, and
  // HandleWorldMetaData completely unmodified:
  // 1. ServerAssets: defers item and block atlas threads so
  //    WaitForRealAssetLoading() can run Entity + colormaps -> Item -> Block
  //    sequentially, avoiding Vintage Story's unlocked
  //    BlockAtlasManager.textureNamesDict and GameLaunchTasks startup races.
  // 2. ServerReady: runs SimulateHandleServerReady() so CatalogSounds receives
  //    null instead of StartSlowLoadingSoundsWhenReady (preventing background
  //    .ogg decoding).
  // 3. LevelFinalize: stops InWorldStopwatch immediately so StepTicks advances
  //    InWorldEllapsedMs deterministically without wall-clock drift.
  private void InstallHeadlessStartupHandlers() {
    // Pre-size GameLaunchTasks so Queue<ClientTask> never resizes its backing
    // array during startup.
    Client.GameLaunchTasks.EnsureCapacity(64);

    ServerPacketHandler<Packet_Server> realServerAssetsHandler =
        Client.PacketHandlers[Packet_ServerIdEnum.ServerAssets];
    ServerPacketHandler<Packet_Server> realLevelFinalizeHandler =
        Client.PacketHandlers[Packet_ServerIdEnum.LevelFinalize];

    Client.PacketHandlers[Packet_ServerIdEnum.ServerAssets] = packet => {
      Client.CsStartup.DeferItemAndBlockAtlasLoading();
      realServerAssetsHandler?.Invoke(packet);
    };
    Client.PacketHandlers[Packet_ServerIdEnum.ServerReady] =
        _ => SimulateHandleServerReady();
    Client.PacketHandlers[Packet_ServerIdEnum.LevelFinalize] = packet => {
      realLevelFinalizeHandler?.Invoke(packet);
      Client.InWorldStopwatch.Stop();
    };
  }

  // Simulates ClientSystemStartup.HandleServerReady() without starting slow
  // async .ogg decoding. Passing null to CatalogSounds keeps
  // loadSoundsSlowPrerequisites at 0 so StartSlowLoadingMusicAndSounds()'s
  // increment only reaches 1 (never 2) and ScreenManager.LoadSoundsSlow_Async
  // never runs.
  private void SimulateHandleServerReady() {
    _modHandler?.RunModPhase(ModRunPhase.Normal);
    ScreenManager.CatalogSounds(null);
    Client.SendRequestJoin();
  }

  private void CompleteHandshake() {
    // Phase 1: Deliver ServerIdentification (loading client mods and
    // ClassRegistry mappings) and ServerReady (which sends RequestJoin).
    _glContext.MakeCurrent();
    Client.networkProc.OnSeperateThreadGameTick(0.05f);
    Client.ExecuteMainThreadTasks(0.05f);
    // Pump the server until its clientPacketsParser thread parses RequestJoin
    // and HandleRequestJoin delivers LevelInitialize, LevelDataChunk(100%),
    // WorldMetaData, ServerAssets, and PlayerData.
    Stopwatch joinWait = Stopwatch.StartNew();
    while (!Client.AssetsReceived && joinWait.ElapsedMilliseconds < 5000) {
      _server.StepTicks(1, 50);
      Client.networkProc.OnSeperateThreadGameTick(0.05f);
      if (Client.GameLaunchTasks.Count > 0) {
        Client.ExecuteMainThreadTasks(0.05f);
      } else {
        Thread.Sleep(1);
      }
    }

    // Phase 2: Drive real ClientSystemStartup.HandleServerAssets_Initial() and
    // wait for all three texture atlases, tessellation, and player spawn.
    WaitForRealAssetLoading(waitForSpawn: true);

    // Send ClientPlaying (29) after GeneralPacketHandler's native
    // ClientLoaded (26) packet so the server transitions this client to
    // EnumClientState.Playing even when CharacterSystem hooks IsPlayerReady.
    Client.api.Network.SendPlayerNowReady();
    // Pump both directions so the server processes ClientLoaded/ClientPlaying
    // and streams initial chunks (including block entities).
    SyncWithServer(3, 50);
    // Advance InWorldStopwatch past SystemMouseInWorldInteractions' 250 ms
    // BuildRepeatDelay so the first simulated click runs immediately.
    Client.InWorldStopwatch.AdvanceMilliseconds(300);
  }

  // Pumps ClientMain.ExecuteMainThreadTasks (matching
  // GuiScreenConnectingToServer.RenderToDefaultFramebuffer) and drives Vintage
  // Story's real ClientSystemStartup.HandleServerAssets_Initial() atlas
  // pipelines sequentially:
  //   Entity + colormaps -> Item collection -> Block collection ->
  //   Item finalization + BeginItemTesselation ->
  //   Block finalization + Step9 -> tessellation, finalization, and spawn.
  //
  // Deferring item and block collection threads eliminates three pre-existing
  // concurrency races in Vintage Story:
  // 1. BlockAtlasManager.CollectTextures() and ClientWorldMap.LoadColorMaps()
  //    mutating unlocked textureNamesDict concurrently (which throws
  //    IndexOutOfRangeException in PopulateTextureAtlassesFromTextures() and
  //    then crashes with NullReferenceException when XPlatInterface is null).
  // 2. Multiple startup threads mutating unlocked ClientMain.GameLaunchTasks
  //    concurrently with ExecuteMainThreadTasks().
  // 3. OnAllAssetsLoadedAndClientJoined() calling
  //    AssetManager.UnloadAssets(AssetCategory.textures) while entity or item
  //    atlas threads are still reading textures.
  //
  // ClientSystemStartup.FinaliseTextureAtlas() runs in three stages:
  // - Stage A (main thread): uploads packed atlas bitmaps to OpenGL textures.
  // - Stage B (GameLaunchTasks when !OffThreadMipMapCreation, else
  //   TyronThreadPool): generates OpenGL mipmaps for the uploaded textures.
  // - Stage C (TyronThreadPool): computes TextureAtlasPosition UVs,
  //   UnknownTexturePos, and average/random colors, disposes CPU pixel buffers,
  //   and invokes onCompleted (null for entity, BeginItemTesselation for item,
  //   HandleServerAssets_Step9 for block).
  //
  // Shared mutable state that constrains parallelism across phases:
  // - Client.GameLaunchTasks: unlocked Queue<ClientTask> mutated by all three
  //   collection threads, Stage C's BeginItemTesselation/Step9 callbacks,
  //   TesselateBlocksForInventory_ASync, and the main thread.
  // - Client.BlockAtlasManager.textureNamesDict: unlocked OrderedDictionary
  //   written by LoadColorMaps and collectionThreadBlockAtlas.
  // - Client.TesselatorManager.{activeThreads, itemshapes, itemloadingdone}:
  //   LoadEntityShapesAsync and LoadBlockShapes share activeThreads;
  //   LoadBlockShapes reads itemshapes after itemloadingdone is set by item
  //   collection, then sets DoneBlockAndItemShapeLoading for
  //   BeginItemTesselation.
  // - AssetManager IAsset.Data (AssetCategory.textures): nulled by Phase 6's
  //   OnAllAssetsLoadedAndClientJoined() while atlas threads read textures.
  private void WaitForRealAssetLoading(bool waitForSpawn) {
    _glContext.MakeCurrent();
    Stopwatch deadline = Stopwatch.StartNew();

    // Phase 0: Ensure HandleServerAssets_Initial() has run (assets-only mode
    // enqueues it on GameLaunchTasks; connected mode ran it in Phase 1 of
    // CompleteHandshake).
    // Shared state: Client.AssetsReceived, Client.GameLaunchTasks.
    while (!Client.AssetsReceived) {
      ThrowIfAssetLoadingFailedOrTimedOut(deadline, waitForSpawn);
      Client.ExecuteMainThreadTasks(0f);
      if (!Client.AssetsReceived) {
        Thread.Sleep(1);
      }
    }

    // Phase 1: Wait for HandleServerAssets_Step1, entity-atlas collection, and
    // LoadColorMaps to finish, then finalize the entity atlas completely before
    // starting item or block atlas collection.
    // Shared state:
    // - HandleServerAssets_Step1 writes Client.Blocks, Client.Items,
    //   Client.EntityTypes, and {item,block}ShapesPrerequisites.
    // - collectionThreadEntityAtlas writes EntityAtlasManager,
    //   TesselatorManager.activeThreads (via LoadEntityShapesAsync), and
    //   Client.GameLaunchTasks (enqueuing FinaliseTextureAtlas("entity")).
    // - LoadColorMaps writes BlockAtlasManager.textureNamesDict and
    //   Client.DoneColorMaps (does not touch GameLaunchTasks,
    //   ItemAtlasManager, or TesselatorManager).
    // - Stage C (entity) writes only EntityAtlasManager (onCompleted is null).
    //   Wait: Stage B_entity may enqueue onto GameLaunchTasks when
    //   !OffThreadMipMapCreation, so it is drained here before Phase 2.
    //   (Overlapping LoadColorMaps/Stage C_entity with Phase 2 is the only
    //   remaining safe cross-phase parallelism; kept sequential for simplicity
    //   since total serialization overhead is ~36 ms/boot.)
    WaitUntil(deadline, waitForSpawn: false,
              () => Client.Blocks != null && Client.DoneColorMaps &&
                    Client.CsStartup.ItemShapesPrerequisites == 1 &&
                    Client.CsStartup.BlockShapesPrerequisites == 1 &&
                    Client.CsStartup.TryJoinEntityCollectionThread(10) &&
                    !HasActiveClientStartupPoolTasks());
    Client.ExecuteMainThreadTasks(0f);
    WaitUntil(deadline, waitForSpawn: false,
              () => Client.EntityAtlasManager.UnknownTexturePos != null &&
                    !HasActiveClientStartupPoolTasks());
    while (Client.GameLaunchTasks.Count > 0) {
      ThrowIfAssetLoadingFailedOrTimedOut(deadline, waitForSpawn: false);
      Client.ExecuteMainThreadTasks(0f);
    }

    // Phase 2: Run item-atlas collection to completion (leaving its
    // FinaliseTextureAtlas task queued so BeginItemTesselation waits until
    // block collection finishes).
    // Shared state: ItemAtlasManager, TesselatorManager.{itemshapes,
    // itemloadingdone} (consumed by Phase 3's LoadBlockShapes),
    // AssetManager texture data, and Client.GameLaunchTasks.
    Client.CsStartup.StartLoadingItemShapesWhenReady();
    WaitUntil(deadline, waitForSpawn: false,
              () => Client.CsStartup.TryJoinItemCollectionThread(10));

    // Phase 3: Run block-atlas collection to completion (after colormaps have
    // already finished writing BlockAtlasManager.textureNamesDict).
    // Shared state: BlockAtlasManager.textureNamesDict (collides with Phase 1's
    // LoadColorMaps), TesselatorManager.{activeThreads, itemshapes,
    // itemloadingdone, shapes}, Client.DoneBlockAndItemShapeLoading (read by
    // Phase 4's BeginItemTesselation), AssetManager texture data, and
    // Client.GameLaunchTasks.
    Client.CsStartup.StartLoadingBlockShapesWhenReady();
    WaitUntil(deadline, waitForSpawn: false,
              () => Client.CsStartup.TryJoinBlockCollectionThread(10));
    Client.MusicEngine?.JoinThreads();

    // Phase 4: Finalize item atlas (Stage A/B/C) and wait for Stage C (which
    // runs on TyronThreadPool to compute atlas UVs, UnknownTexturePos, and
    // average/random colors, dispose CPU pixel buffers, and invoke
    // BeginItemTesselation) to finish enqueueing its tasks on GameLaunchTasks
    // before starting block finalization.
    // Shared state: ItemAtlasManager, Client.GameLaunchTasks (collides with
    // Phase 5's Stage C_block), and Client.DoneBlockAndItemShapeLoading
    // (already set by Phase 3).
    int expectedAfterItemStageC =
        Client.GameLaunchTasks.Count - 1 +
        (ClientSettings.OffThreadMipMapCreation ? 0 : 1) + 2;
    Client.ExecuteMainThreadTasks(0f);
    WaitUntil(deadline, waitForSpawn: false,
              () => Client.ItemAtlasManager.UnknownTexturePos != null &&
                    Client.GameLaunchTasks.Count >= expectedAfterItemStageC &&
                    !HasActiveClientStartupPoolTasks());

    // Phase 5: Finalize block atlas (Stage A/B/C) and wait for Stage C to
    // invoke HandleServerAssets_Step9 (enqueueing its task on GameLaunchTasks).
    // Shared state: BlockAtlasManager and Client.GameLaunchTasks (collides with
    // Phase 4's Stage C_item and Phase 6's ExecuteMainThreadTasks).
    int expectedAfterBlockStageC =
        Client.GameLaunchTasks.Count - 1 +
        (ClientSettings.OffThreadMipMapCreation ? 0 : 1) + 1;
    Client.ExecuteMainThreadTasks(0f);
    WaitUntil(deadline, waitForSpawn: false,
              () => Client.BlockAtlasManager.UnknownTexturePos != null &&
                    Client.GameLaunchTasks.Count >= expectedAfterBlockStageC &&
                    !HasActiveClientStartupPoolTasks());

    // Phase 6: Drain item tessellation, Step 9 + async block tessellation
    // (waiting for both async tessellation tasks to finish before draining
    // further GameLaunchTasks), Steps 10/11, OnAllAssetsLoaded, and spawn.
    // Shared state:
    // - TesselateBlocksForInventory_ASync writes Client.GameLaunchTasks
    //   (enqueuing FinishInventoryMeshes) and FinishedAsyncBlockTesselation.
    // - TesselateBlocks_Async writes TesselatorManager.blockModelDatas and
    //   FinishedAsyncBlockTesselation (runs in parallel with inventory
    //   tessellation).
    // - OnAllAssetsLoadedAndClientJoined nulls AssetManager IAsset.Data for
    //   AssetCategory.textures (safe now that Phases 1-3 already exited).
    bool waitedForBlockTesselation = false;
    while (true) {
      ThrowIfAssetLoadingFailedOrTimedOut(deadline, waitForSpawn);
      if (waitForSpawn && waitedForBlockTesselation) {
        Client.networkProc.OnSeperateThreadGameTick(0.05f);
      }
      if (Client.BlocksReceivedAndLoaded &&
          Client.BlockAtlasManager.UnknownTexturePos != null &&
          Client.ItemAtlasManager.UnknownTexturePos != null &&
          Client.EntityAtlasManager.UnknownTexturePos != null &&
          Client.TesselatorManager.itemModelRefsInventory != null &&
          (!waitForSpawn || (Client.Spawned && Client.EntityPlayer != null)) &&
          Client.GameLaunchTasks.Count == 0 &&
          !HasActiveClientStartupPoolTasks()) {
        break;
      }

      int launchTasksBefore = Client.GameLaunchTasks.Count;
      Client.ExecuteMainThreadTasks(0f);
      if (!waitedForBlockTesselation && !Client.AssetLoadingOffThread) {
        WaitUntil(
            deadline, waitForSpawn: false,
            () => Client.TesselatorManager.FinishedAsyncBlockTesselation >= 2 &&
                  !HasActiveClientStartupPoolTasks());
        waitedForBlockTesselation = true;
      } else if (launchTasksBefore == 0) {
        Thread.Sleep(1);
      }
    }

    Client.CsStartup.JoinCollectionThreads();
    Client.MusicEngine?.JoinThreads();
  }

  private void WaitUntil(Stopwatch deadline, bool waitForSpawn,
                         Func<bool> cond) {
    while (!cond()) {
      ThrowIfAssetLoadingFailedOrTimedOut(deadline, waitForSpawn);
      Thread.Sleep(1);
    }
  }

  private void ThrowIfAssetLoadingFailedOrTimedOut(Stopwatch deadline,
                                                   bool waitForSpawn) {
    if (!Client.KillNextFrame && deadline.ElapsedMilliseconds < 60000) {
      return;
    }
    string reason = Client.KillNextFrame
                        ? "Client startup thread crashed during real " +
                              "ClientSystemStartup asset loading "
                        : "TestClient timed out waiting for real " +
                              "ClientSystemStartup asset loading to complete ";
    throw new InvalidOperationException(
        reason +
        $"(BlocksReceivedAndLoaded={Client.BlocksReceivedAndLoaded}, " +
        $"BlockAtlas={Client.BlockAtlasManager.UnknownTexturePos != null}, " +
        $"ItemAtlas={Client.ItemAtlasManager.UnknownTexturePos != null}, " +
        $"EntityAtlas={Client.EntityAtlasManager.UnknownTexturePos != null}, " +
        $"ItemMeshes={Client.TesselatorManager.itemModelRefsInventory != null}, " +
        $"GameLaunchTasks={Client.GameLaunchTasks.Count}, " +
        $"Spawned={Client.Spawned}, " +
        $"EntityPlayer={Client.EntityPlayer != null}, " +
        $"WaitForSpawn={waitForSpawn}).\n" +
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

  /// <summary>
  /// Deterministically advances the client by <paramref name="count"/> ticks of
  /// <paramref name="stepMillis"/> simulated milliseconds: drains incoming
  /// server packets, executes main-thread tasks, triggers game ticks, and runs
  /// <c>EnumRenderStage.Done</c> (driving
  /// <see cref="SystemMouseInWorldInteractions"/> picking and click input).
  /// </summary>
  public void StepTicks(int count = 1, int stepMillis = 50) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentOutOfRangeException.ThrowIfNegative(count);
    ArgumentOutOfRangeException.ThrowIfNegative(stepMillis);

    float dt = stepMillis / 1000f;
    _glContext.MakeCurrent();
    for (int i = 0; i < count; i++) {
      _realPlatform.UptimeStopwatch.AdvanceMilliseconds(stepMillis);
      Client.InWorldStopwatch.AdvanceMilliseconds(stepMillis);
      // Matches ClientThread.Process() polling the "networkproc" thread.
      Client.networkProc.OnSeperateThreadGameTick(dt);
      SimulateMainGameLoop(dt);
    }
  }

  // Simulates ClientMain.MainGameLoop() (draining queued network/main-thread
  // tasks before running the tick/done stages so newly received packets apply
  // on the same step).
  private void SimulateMainGameLoop(float dt) {
    Client.ExecuteMainThreadTasks(dt);
    if (Client.BlocksReceivedAndLoaded && Client.Spawned) {
      SimulateMainRenderLoop(dt);
      // Call real RenderToDefaultFramebuffer() with ShouldRender2DOverlays
      // temporarily disabled so simulation ticks run PerspectiveMode,
      // GlDepthFunc, and EnumRenderStage.Done without redrawing every open 2D
      // HUD/dialog on each tick (GlPopMatrix guards Count > 1 so skipping
      // OrthoMode is safe).
      bool prevOverlays = Client.ShouldRender2DOverlays;
      Client.ShouldRender2DOverlays = false;
      try {
        Client.RenderToDefaultFramebuffer(dt);
      } finally {
        Client.ShouldRender2DOverlays = prevOverlays;
      }
    }
  }

  // Simulates ClientMain.MainRenderLoop()'s game-tick dispatch without running
  // per-frame mouse/camera updates or 3D shadow/opaque/OIT render passes on
  // every headless tick.
  private void SimulateMainRenderLoop(float dt) {
    _ = dt;
    Client.eventManager?.TriggerGameTick(Client.InWorldEllapsedMs, Client);
  }

  /// <summary>
  /// Alternates ticking the connected <see cref="TestServer"/> and this
  /// <see cref="TestClient"/> so packets flow in both directions.
  /// </summary>
  public void SyncWithServer(int rounds = 5, int stepMillis = 50) {
    _ = StepUntil(() => false, rounds, stepMillis, stepServer: true);
  }

  /// <summary>
  /// Steps this client (and optionally its paired <see cref="TestServer"/>) by
  /// <paramref name="stepMillis"/> per iteration until
  /// <paramref name="condition"/> returns <c>true</c> or
  /// <paramref name="maxSteps"/> iterations complete.
  /// </summary>
  /// <param name="condition">Predicate checked before each step and after the
  /// final step.</param>
  /// <param name="maxSteps">Maximum number of steps to execute.</param>
  /// <param name="stepMillis">Simulated milliseconds per step.</param>
  /// <param name="stepServer">When <c>true</c> (default), steps the paired
  /// <see cref="TestServer"/> before each client step.</param>
  /// <returns><c>true</c> if <paramref name="condition"/> became <c>true</c>;
  /// otherwise <c>false</c>.</returns>
  public bool StepUntil(Func<bool> condition, int maxSteps = 10,
                        int stepMillis = 50, bool stepServer = true) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentNullException.ThrowIfNull(condition);
    ArgumentOutOfRangeException.ThrowIfNegative(maxSteps);
    ArgumentOutOfRangeException.ThrowIfNegative(stepMillis);

    for (int i = 0; i < maxSteps && !condition(); i++) {
      if (stepServer) {
        _server.StepTicks(1, stepMillis);
      }
      StepTicks(1, stepMillis);
    }
    return condition();
  }

  /// <summary>
  /// Returns the first loaded <see cref="GuiDialog"/> of type
  /// <typeparamref name="T"/>, or <c>null</c> if none is registered.
  /// </summary>
  public T FindDialog<T>()
      where T : GuiDialog {
    ObjectDisposedException.ThrowIf(_disposed, this);
    return Api.Gui.LoadedGuis.OfType<T>().FirstOrDefault();
  }

  /// <summary>
  /// Invokes the registered handler for <paramref name="hotkeyCode"/> (for
  /// example, <c>"inventorydialog"</c>, <c>"toolmodeselect"</c>,
  /// <c>"worldmapdialog"</c>, or <c>"handbook"</c>).
  /// <para>The authoritative complete list for a running client is
  /// <c>Api.Input.HotKeys</c> (<c>Code</c> mapped to human-readable
  /// <c>Name</c>), because core built-in codes live in
  /// <c>HotkeyManager.RegisterDefaultHotKeys()</c> inside closed-source
  /// <c>VintagestoryLib</c>. Mod-added codes appear in <c>RegisterHotKey</c>
  /// calls in the public <c>anegostudios/vsessentialsmod</c> and
  /// <c>anegostudios/vssurvivalmod</c> repositories (such as
  /// <c>"worldmapdialog"</c>, <c>"worldmaphud"</c>, <c>"handbook"</c>, and
  /// <c>"journal"</c>). The official wiki has no complete hotkey-code table,
  /// the in-game Controls screen displays only localized names,
  /// <c>assets/game/lang/en.json</c> embeds only a subset inside
  /// <c>&lt;hk&gt;...&lt;/hk&gt;</c> tags, and <c>clientsettings.json</c>'s
  /// <c>keyMapping</c> lists customized bindings (or all registered codes after
  /// resetting key mappings).</para>
  /// </summary>
  public bool TriggerHotKey(string hotkeyCode) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentException.ThrowIfNullOrEmpty(hotkeyCode);
    if (!Api.Input.HotKeys.TryGetValue(hotkeyCode, out HotKey hotkey)) {
      throw new KeyNotFoundException(
          $"Hotkey '{hotkeyCode}' is not registered on this TestClient.");
    }
    if (hotkey.Handler == null) {
      throw new InvalidOperationException(
          $"Hotkey '{hotkeyCode}' has no handler registered.");
    }
    // Invoke HotKey.Handler directly by hotkey code (matching
    // ClientSystemStartup.HandleLevelFinalize's escapemenudialog call) rather
    // than synthesizing a KeyEvent for HotkeyManager.TriggerHotKey(), which
    // matches by physical key bindings, modifier state, and game mode.
    return hotkey.Handler(hotkey.CurrentMapping);
  }

  /// <summary>
  /// Simulates a single press-and-release (or held) right-click targeting
  /// nothing so Vintage Story routes directly to the active held item via
  /// <c>HandleMouseInteractionsNoBlockSelected</c> (for example, eating food
  /// via <c>client.RightClick(holdMillis: 1200)</c>).
  /// <para>Clears both <c>BlockSelection</c> and <c>EntitySelection</c> for the
  /// click. When <paramref name="holdMillis"/> &gt; 0 and a held-item
  /// interaction starts, delivers <c>StartHeldItemUse</c> at <c>t = 0</c>,
  /// steps server and client clocks together in 50 ms increments (driving
  /// <c>OnHeldUseStep</c> via <c>HandleHandInteraction</c>), and finally
  /// releases right-click to run <c>OnHeldUseCancel(..., ReleasedMouse)</c>,
  /// <c>OnHeldUseStop</c>, and <c>StopHeldItemUse</c>.</para>
  /// </summary>
  /// <param name="shiftKey">Whether Shift is held during the click.</param>
  /// <param name="holdMillis">Simulated milliseconds to hold right-click before
  /// releasing; defaults to <c>0</c> for an immediate
  /// click-and-release.</param>
  public void RightClick(bool shiftKey = false, int holdMillis = 0) {
    RightClickInternal(null, null, shiftKey, holdMillis);
  }

  /// <summary>
  /// Simulates a single press-and-release (or held) right-click targeting
  /// <paramref name="blockSelection"/> through Vintage Story's real
  /// <see cref="SystemMouseInWorldInteractions"/> flow
  /// (<c>HandleMouseInteractionsBlockSelected</c>, respecting
  /// <paramref name="shiftKey"/>, <c>HeldPriorityInteract</c>, and
  /// <c>PlacedPriorityInteract</c>).
  /// <para>Relative to the lifecycle documented on
  /// <see href="https://wiki.vintagestory.at/Modding:Right_click_events"/>,
  /// this runs the <c>start</c> phase (<c>OnBlockInteractStart</c>,
  /// <c>OnHeldInteractStart</c>, or <c>OnBlockBuild</c>, sending
  /// <c>StartBlockUse</c>, <c>StartHeldItemUse</c>, or
  /// <c>BlockPlaceOrBreak</c>). When <paramref name="holdMillis"/> &gt; 0 and
  /// an interaction starts, it delivers <c>Start*</c> to the server at
  /// <c>t = 0</c> and steps server and client clocks together in 50 ms
  /// increments (driving <c>OnGameTick</c> → <c>HandleHandInteraction</c> for
  /// <c>OnXXInteractStep</c> and <c>StepBlockUse</c>/<c>StepHeldItemUse</c>
  /// without raycasting away <paramref name="blockSelection"/> or starting a
  /// second click if the interaction finishes early). Finally, if the
  /// interaction is still active, it releases right-click and runs
  /// <c>HandleHandInteraction</c> (<c>OnXXInteractCancel(...,
  /// ReleasedMouse)</c> on the client—which does not run on the server—plus one
  /// <c>OnXXInteractStep</c> if cancel was rejected, followed by
  /// <c>OnXXInteractStop</c> and <c>StopBlockUse</c>/<c>StopHeldItemUse</c> on
  /// both client and server).</para>
  /// <para>Non-<c>ReleasedMouse</c> cancel reasons (<c>MovedAway</c>,
  /// <c>ChangeSlot</c>, <c>Dropped</c>, <c>Death</c>) still require driving the
  /// underlying state or calling <c>Api.Network.SendHandInteraction</c>
  /// directly.</para>
  /// </summary>
  /// <param name="blockSelection">Block targeted by the right-click.</param>
  /// <param name="shiftKey">Whether Shift is held during the click.</param>
  /// <param name="holdMillis">Simulated milliseconds to hold right-click before
  /// releasing; defaults to <c>0</c> for an immediate
  /// click-and-release.</param>
  public void RightClick(BlockSelection blockSelection, bool shiftKey = false,
                         int holdMillis = 0) {
    ArgumentNullException.ThrowIfNull(blockSelection);
    RightClickInternal(blockSelection, null, shiftKey, holdMillis);
  }

  /// <summary>
  /// Simulates a single press-and-release (or held) right-click targeting
  /// <paramref name="entitySelection"/> through Vintage Story's real
  /// <see cref="SystemMouseInWorldInteractions"/> flow.
  /// <para>Clears <c>BlockSelection</c> and invokes
  /// <c>HandleMouseInteractionsNoBlockSelected</c>, which first attempts to use
  /// the active held item against the entity
  /// (<c>SendHandInteraction</c> with <c>OnEntityId</c>, supporting
  /// <paramref name="holdMillis"/>). If the held item does not handle the
  /// click, it invokes <c>Entity.OnInteract(..., EnumInteractMode.Interact)</c>
  /// on the client and sends <c>ClientPackets.EntityInteraction</c> (packet ID
  /// 17), causing the server to fire
  /// <c>IServerEventAPI.OnPlayerInteractEntity</c> and
  /// <c>Entity.OnInteract(..., EnumInteractMode.Interact)</c>.</para>
  /// </summary>
  /// <param name="entitySelection">Entity targeted by the right-click.
  /// <see cref="EntitySelection.Entity"/> must belong to this
  /// <see cref="TestClient"/>'s client world (for example, looked up via
  /// <c>client.World.GetEntityById(id)</c>). Omitted <c>Position</c>,
  /// <c>HitPosition</c>, and <c>Face</c> fields default to the entity's
  /// position, zero, and <see cref="BlockFacing.NORTH"/> respectively.</param>
  /// <param name="shiftKey">Whether Shift is held during the click.</param>
  /// <param name="holdMillis">Simulated milliseconds to hold right-click before
  /// releasing; defaults to <c>0</c> for an immediate
  /// click-and-release.</param>
  public void RightClick(EntitySelection entitySelection, bool shiftKey = false,
                         int holdMillis = 0) {
    ArgumentNullException.ThrowIfNull(entitySelection);
    RightClickInternal(null, entitySelection, shiftKey, holdMillis);
  }

  private void RightClickInternal(BlockSelection blockSelection,
                                  EntitySelection entitySelection,
                                  bool shiftKey, int holdMillis) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentOutOfRangeException.ThrowIfNegative(holdMillis);
    if (Client.EntityPlayer == null) {
      throw new InvalidOperationException(
          "Cannot right-click without a connected player.");
    }
    if (_mouseInWorld == null) {
      throw new InvalidOperationException(
          "Cannot right-click when SystemMouseInWorldInteractions " +
          "is excluded by ClientOptions.DenySystems.");
    }
    if (entitySelection != null) {
      if (entitySelection.Entity == null) {
        throw new ArgumentException("EntitySelection.Entity must not be null.",
                                    nameof(entitySelection));
      }
      if (entitySelection.Entity.World != World) {
        throw new ArgumentException(
            "EntitySelection.Entity must belong to this TestClient's client " +
                "world (look it up via client.World.GetEntityById(id)).",
            nameof(entitySelection));
      }
    }

    _glContext.MakeCurrent();
    BlockSelection prevSelection = Client.EntityPlayer.BlockSelection;
    EntitySelection prevEntitySelection = Client.EntityPlayer.EntitySelection;
    bool prevShift = Client.EntityPlayer.Controls.ShiftKey;
    bool prevRight = Client.InWorldMouseState.Right;
    bool prevGrabbed = Client.MouseGrabbed;
    try {
      Client.EntityPlayer.BlockSelection = blockSelection?.Clone();
      if (entitySelection == null) {
        // Clear EntitySelection so a stray entity cannot intercept a
        // held-item-only or block click.
        Client.EntityPlayer.EntitySelection = null;
      } else {
        // EntitySelection.Clone(), ClientPackets.EntityInteraction(), and
        // ClientMain.SendHandInteraction() dereference Position, HitPosition,
        // and Face without null checks.
        Client.EntityPlayer.EntitySelection = new EntitySelection {
          Entity = entitySelection.Entity,
          Position =
              (entitySelection.Position ?? entitySelection.Entity.Pos.XYZ)
                  .Clone(),
          Face = entitySelection.Face ?? BlockFacing.NORTH,
          HitPosition = (entitySelection.HitPosition ?? new Vec3d()).Clone(),
          SelectionBoxIndex = entitySelection.SelectionBoxIndex
        };
      }
      Client.EntityPlayer.Controls.ShiftKey = shiftKey;
      Client.InWorldMouseState.Right = true;
      Client.MouseGrabbed = true;
      if (shiftKey != prevShift) {
        SimulatePlayerControlSendShiftKey(shiftKey);
      }
      // HandleMouseInteractions*Selected ignores clicks within its 250 ms
      // BuildRepeatDelay cooldown (InWorldEllapsedMs - lastbuildMilliseconds).
      // Because TestClient freezes InWorldStopwatch, advancing 300 ms ensures
      // repeated RightClick calls are not silently dropped.
      Client.InWorldStopwatch.AdvanceMilliseconds(300);
      SimulateUpdatePickingRightClick();
      if (holdMillis > 0 &&
          Client.EntityPlayer.Controls.HandUse != EnumHandInteract.None) {
        // Deliver Start* at t = 0 so server Controls.UsingBeginMS matches the
        // start of the simulated hold duration.
        _server.StepTicks(1, 0);
        const int holdStepMs = 50;
        for (int elapsed = 0;
             elapsed < holdMillis &&
             Client.EntityPlayer.Controls.HandUse != EnumHandInteract.None;) {
          int tickMs = Math.Min(holdStepMs, holdMillis - elapsed);
          elapsed += tickMs;
          float dt = tickMs / 1000f;
          _server.StepTicks(1, tickMs);
          _realPlatform.UptimeStopwatch.AdvanceMilliseconds(tickMs);
          Client.InWorldStopwatch.AdvanceMilliseconds(tickMs);
          Client.networkProc.OnSeperateThreadGameTick(dt);
          Client.ExecuteMainThreadTasks(dt);
          // Run game ticks (driving SystemMouseInWorldInteractions.OnGameTick
          // -> HandleHandInteraction) without running UpdatePicking's raycast
          // or starting a second click once HandUse returns to None.
          SimulateMainRenderLoop(dt);
        }
      }
      // Release the right mouse button and run HandleHandInteraction if the
      // interaction is still active, so OnXXInteractCancel(ReleasedMouse) ->
      // OnXXInteractStop run on the client and StopBlockUse / StopHeldItemUse
      // reach the server (clearing server Controls.HandUse).
      if (Client.EntityPlayer.Controls.HandUse != EnumHandInteract.None) {
        Client.InWorldMouseState.Right = false;
        _mouseInWorld.HandleHandInteractionInternal(0.05f);
      }
      if (holdMillis > 0) {
        // Flush Stop* to the server at the exact end of the hold duration.
        _server.StepTicks(1, 0);
      }
    } finally {
      if (shiftKey != prevShift) {
        SimulatePlayerControlSendShiftKey(prevShift);
      }
      Client.InWorldMouseState.Right = prevRight;
      Client.EntityPlayer.Controls.ShiftKey = prevShift;
      Client.EntityPlayer.Controls.HandUse = EnumHandInteract.None;
      Client.EntityPlayer.BlockSelection = prevSelection;
      Client.EntityPlayer.EntitySelection = prevEntitySelection;
      Client.MouseGrabbed = prevGrabbed;
    }
  }

  // Simulates SystemPlayerControl.SendServerPackets() for ShiftKey without
  // registering SystemPlayerControl.OnGameTick (which overwrites
  // EntityControls from KeyboardState every 20 ms).
  private void SimulatePlayerControlSendShiftKey(bool down) {
    Client.SendPacketClient(new Packet_Client {
      Id = Packet_ClientIdEnum.MoveKeyChange,
      MoveKeyChange =
          new Packet_MoveKeyChange { Key = (int)EnumEntityAction.ShiftKey,
                                     Down = down ? 1 : 0 }
    });
  }

  // Simulates SystemMouseInWorldInteractions.UpdatePicking() by skipping
  // UpdateCurrentSelection()'s 3D camera raycast and dispatching to the real
  // HandleMouseInteractionsNoBlockSelected() or
  // HandleMouseInteractionsBlockSelected() handler.
  private void SimulateUpdatePickingRightClick() {
    if (Client.EntityPlayer.BlockSelection == null) {
      _mouseInWorld.HandleMouseInteractionsNoBlockSelectedInternal(0.05f);
    } else {
      _mouseInWorld.HandleMouseInteractionsBlockSelectedInternal(0.05f);
    }
  }

  /// <summary>
  /// Renders <paramref name="dialog"/> using Vintage Story's real OpenGL GUI
  /// pipeline on the headless OpenGL context and returns the resulting pixel
  /// snapshot.
  /// </summary>
  /// <param name="dialog">The dialog to render.</param>
  public RenderedDialog RenderDialog(GuiDialog dialog) {
    ArgumentNullException.ThrowIfNull(dialog);
    return RenderDialogs([dialog]);
  }

  /// <summary>
  /// Renders <paramref name="dialogs"/> in order using Vintage Story's real
  /// OpenGL GUI pipeline on the headless OpenGL context, cropping tightly to
  /// the bounding box of rendered non-transparent pixels, and returns the
  /// resulting pixel snapshot.
  /// </summary>
  /// <param name="dialogs">The dialogs to render, in draw order.</param>
  public RenderedDialog RenderDialogs(IEnumerable<GuiDialog> dialogs) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentNullException.ThrowIfNull(dialogs);
    List<GuiDialog> list = [..dialogs];
    if (list.Count == 0) {
      throw new ArgumentException("At least one dialog is required.",
                                  nameof(dialogs));
    }
    foreach (GuiDialog dialog in list) {
      ArgumentNullException.ThrowIfNull(dialog);
    }

    int winW = _platform.WindowSize.Width;
    int winH = _platform.WindowSize.Height;
    _glContext.MakeCurrent();

    PrepareEntitiesForGuiRender();
    SimulateScreenManagerRenderGui(list, winW, winH);
    using SKBitmap fullFrame = SimulateGrabScreenshot(winW, winH);
    using SKBitmap cropped = CropToVisiblePixels(fullFrame);
    if (cropped.Width <= 0 || cropped.Height <= 0) {
      string names = string.Join(", ", list.Select(d => d.DebugName));
      throw new InvalidOperationException(
          $"Dialog(s) '{names}' rendered no visible pixels inside the " +
          $"virtual window ({winW}x{winH}).");
    }
    // Mark the shared pixel buffer immutable so SKImage.FromBitmap wraps
    // cropped's strided view without copying the pixels.
    cropped.SetImmutable();
    return new RenderedDialog(SKImage.FromBitmap(cropped));
  }

  private void PrepareEntitiesForGuiRender() {
    if (Client.EntityPlayer == null || _renderEntities == null) {
      return;
    }

    // Calls Vintage Story's real SystemRenderEntities.OnBeforeRender(0f) so
    // EntityRenderer.BeforeRender (triggering TesselateShape when !ShapeFresh)
    // and AnimationManager.OnClientFrame (updating TpAnimManager joint
    // matrices) execute natively without triggering unrelated
    // EnumRenderStage.Before listeners (such as player physics or weather).
    _renderEntities.OnBeforeRenderInternal(0f);

    // EntityShapeRenderer.TesselateShape() sets EntityPlayer.tesselating = true
    // synchronously inside OnTesselation(), tessellates on TyronThreadPool, and
    // enqueues "uploadentitymesh" onto Client.MainThreadTasks (which uploads
    // thirdPersonMeshRef and then calls OnTesselated() to clear tesselating).
    RunMainTasksUntil(5000, () => !Client.EntityPlayer.Tesselating);
  }

  // Simulates ScreenManager.Render()'s 2D overlay pass setup on a clean
  // transparent target without running the preceding 3D primary/post-process
  // pipeline.
  private void SimulateScreenManagerRenderGui(List<GuiDialog> dialogs, int winW,
                                              int winH) {
    // Point drawing calls at the main offscreen canvas (sized to the virtual
    // window) and wipe both its pixels (to fully transparent) and stored depth
    // values so leftovers from an earlier render cannot bleed through or hide
    // the new dialog.
    _platform.LoadFrameBuffer(EnumFrameBuffer.Default);
    GL.ClearColor(0f, 0f, 0f, 0f);
    GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

    // Track per-pixel distance (Z depth) and record each drawn pixel's depth so
    // closer UI layers and 3D item/character previews properly cover what lies
    // behind them.
    _platform.GlEnableDepthTest();
    _platform.GlDepthMask(true);
    // Allow a newly drawn pixel to overwrite one at the exact same Z depth.
    // GuiComposer draws both dialog backgrounds and interactive 2D overlays
    // (inventory slot squares, empty-slot icons, active tab highlights) at
    // z = 50f, so a strict "closer only" rule would drop the overlays.
    _platform.GlDepthFunc(EnumDepthFunction.Lequal);
    // Draw triangles regardless of which way their vertices wind instead of
    // skipping "back-facing" ones, because 2D UI rectangles in top-down screen
    // coordinates can invert triangle orientation.
    _platform.GlDisableCullFace();
    // Mix semi-transparent pixels (dialog backgrounds, shadows, anti-aliased
    // text) with what is already on the canvas instead of replacing underlying
    // pixels outright.
    _platform.GlToggleBlend(true, EnumBlendMode.Standard);
    SimulateRenderToDefaultFramebuffer(dialogs, winW, winH);
    // Restore Vintage Story's normal "closer only" depth rule once GUI
    // rendering finishes.
    _platform.GlDepthFunc(EnumDepthFunction.Less);
  }

  // Simulates ClientMain.RenderToDefaultFramebuffer() for only the requested
  // dialogs without triggering EnumRenderStage.Ortho across unrelated HUDs or
  // EnumRenderStage.Done world picking.
  private void SimulateRenderToDefaultFramebuffer(List<GuiDialog> dialogs,
                                                  int winW, int winH) {
    Client.guiShaderProg = ShaderPrograms.Gui;
    Client.guiShaderProg.Use();
    Client.OrthoMode(winW, winH);
    SimulateGuiManagerRenderFrameGui(dialogs);
    Client.guiShaderProg.Stop();
    Client.PerspectiveMode();
    _platform.GlDepthFunc(EnumDepthFunction.Less);
  }

  // Simulates GuiManager.OnRenderFrameGUI() for only the caller-specified
  // dialogs instead of all open dialogs/HUDs in Client.OpenedGuis.
  private void SimulateGuiManagerRenderFrameGui(List<GuiDialog> dialogs) {
    Client.GlPushMatrix();
    // ClientMain.OrthoMode() translates to z = -19849 inside a [-20001, -0.4]
    // clip volume (only 152 units in front of the far plane). In a live game,
    // earlier dialogs' ZSize offsets push later dialogs forward; offsetting
    // +500 keeps isolated negative-Z elements (such as HudHotbar's temporal
    // gear at z = -200) inside the clip volume.
    Client.GlTranslate(0.0, 0.0, 500.0);
    foreach (GuiDialog dialog in dialogs) {
      dialog.OnRenderGUI(0f);
      Client.GlTranslate(0.0, 0.0, dialog.ZSize);
    }
    Client.GlPopMatrix();
  }

  // Simulates Screenshot.GrabScreenshot() for the full virtual window with
  // SKAlphaType.Premul (the real method uses Unpremul, omits GL.ReadBuffer,
  // and leaks the unflipped SKBitmap when flip == true).
  //
  // Unpremultiplied (straight) alpha stores full RGB channels separately from
  // alpha (R, G, B, A), whereas premultiplied alpha stores RGB already scaled
  // by alpha (R*A/255, G*A/255, B*A/255, A). Because
  // SimulateScreenManagerRenderGui clears framebuffer 0 to (0, 0, 0, 0) and
  // blends with EnumBlendMode.Standard (srcAlpha, 1 - srcAlpha), OpenGL writes
  // premultiplied srcRGB*srcA alongside srcA. Tagging the SKBitmap as Premul
  // lets SkiaSharp unpremultiply back to straight RGBA on pixel reads and PNG
  // export; Unpremul only works over an opaque 3D background (A = 255) and
  // would artificially darken semi-transparent dialog borders and shadows.
  private SKBitmap SimulateGrabScreenshot(int winW, int winH) {
    byte[] rawBytes = new byte[winW * winH * 4];
    _platform.LoadFrameBuffer(EnumFrameBuffer.Default);
    GL.ReadBuffer(ReadBufferMode.Back);
    GL.ReadPixels(0, 0, winW, winH, PixelFormat.Bgra, PixelType.UnsignedByte,
                  rawBytes);
    _platform.CheckGlErrorAlways("RenderDialog");

    // GL.ReadPixels returns bottom-up rows; flip vertically into top-down
    // SKBitmap layout.
    SKBitmap target = new(
        new SKImageInfo(winW, winH, SKColorType.Bgra8888, SKAlphaType.Premul));
    int rowBytes = winW * 4;
    IntPtr dstPtr = target.GetPixels();
    for (int y = 0; y < winH; y++) {
      int srcOffset = (winH - 1 - y) * rowBytes;
      Marshal.Copy(rawBytes, srcOffset, dstPtr + (y * rowBytes), rowBytes);
    }
    target.NotifyPixelsChanged();
    return target;
  }

  // Returns a zero-copy subset view of frame tightly cropped to pixels with
  // alpha > 0 (or an empty 0x0 SKBitmap if no visible pixels were drawn).
  // Cropping by ElementBounds instead leaves phantom transparent margins
  // (EndClip()'s (0, 0) ElementEmptyBounds, closed GuiElementDialogTitleBar
  // dropdowns, invisible GuiElementHoverText, and oversized tab/gear
  // containers).
  private static SKBitmap CropToVisiblePixels(SKBitmap frame) {
    int width = frame.Width;
    int height = frame.Height;
    int srcRowBytes = frame.RowBytes;
    ReadOnlySpan<byte> srcPixels = frame.GetPixelSpan();

    int minX = width;
    int maxX = -1;
    int minY = height;
    int maxY = -1;
    for (int y = 0; y < height; y++) {
      int rowStart = y * srcRowBytes;
      for (int x = 0; x < width; x++) {
        if (srcPixels[rowStart + (x * 4) + 3] != 0) {
          if (x < minX) {
            minX = x;
          }
          if (x > maxX) {
            maxX = x;
          }
          if (y < minY) {
            minY = y;
          }
          if (y > maxY) {
            maxY = y;
          }
        }
      }
    }

    SKBitmap cropped = new();
    if (maxX >= minX) {
      // ExtractSubset shares frame's underlying pixel buffer with an adjusted
      // start offset and the original RowBytes stride, avoiding a pixel copy.
      _ = frame.ExtractSubset(cropped,
                              new SKRectI(minX, minY, maxX + 1, maxY + 1));
    }
    return cropped;
  }

  /// <summary>
  /// Renders <paramref name="dialog"/> via <see cref="RenderDialog"/>, saves it
  /// as a PNG file at <paramref name="outputPath"/>, and returns the pixel
  /// snapshot.
  /// </summary>
  /// <param name="dialog">The dialog to render.</param>
  /// <param name="outputPath">Destination PNG file path.</param>
  public RenderedDialog RenderDialogToPng(GuiDialog dialog, string outputPath) {
    ArgumentNullException.ThrowIfNull(dialog);
    return RenderDialogsToPng([dialog], outputPath);
  }

  /// <summary>
  /// Renders <paramref name="dialogs"/> via <see cref="RenderDialogs"/>, saves
  /// them as a PNG file at <paramref name="outputPath"/>, and returns the pixel
  /// snapshot.
  /// </summary>
  /// <param name="dialogs">The dialogs to render, in draw order.</param>
  /// <param name="outputPath">Destination PNG file path.</param>
  public RenderedDialog RenderDialogsToPng(IEnumerable<GuiDialog> dialogs,
                                           string outputPath) {
    RenderedDialog rendered = RenderDialogs(dialogs);
    try {
      rendered.SavePng(outputPath);
      return rendered;
    } catch {
      rendered.Dispose();
      throw;
    }
  }

  private static bool IsExcludedRenderer(IRenderer renderer,
                                         HashSet<object> excludedTargets) {
    if (renderer == null) {
      return false;
    }
    if (excludedTargets.Contains(renderer)) {
      return true;
    }
    return renderer is DummyRenderer dummy && dummy.action?.Target != null &&
           excludedTargets.Contains(dummy.action.Target);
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

      if (ServerPlayer != null && !_server.Server.ShuttingDown) {
        _server.DisconnectPlayer(ServerPlayer);
      }

      if (Client != null) {
        if (Client.eventManager != null) {
          if (_onDialogOpenedHandler != null) {
            Client.eventManager.OnDialogOpened.Remove(_onDialogOpenedHandler);
          }
          if (_onDialogClosedHandler != null) {
            Client.eventManager.OnDialogClosed.Remove(_onDialogClosedHandler);
          }
        }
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
      RuntimeEnv.DPIHScale = 1f;
      RuntimeEnv.DPIVScale = 1f;
      RuntimeEnv.GUIScale = 1f;
      RuntimeEnv.RetroMode = false;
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
