# StoryTest Internal Architecture & Fake Subsystems

This document is for StoryTest maintainers fixing bugs or adding new Vintage Story subsystem support. For mod-developer usage instructions, see [user-guide.md](user-guide.md).

---

## 1. Architectural Overview

StoryTest runs real Vintage Story server code inside a standard .NET test runner without modifying or recompiling Vintage Story's assemblies. Rather than mocking `ICoreServerAPI` or `IWorldAccessor` from scratch, StoryTest boots a genuine `ServerMain` instance. It replaces only the narrow subsystems incompatible with unit tests and omits unneeded systems and assets for speed. StoryTest also provides a headless client (`TestClient`) that runs real `ClientMain`, `ClientPlatformWindows`, client `ModSystem`s, and GLSL shaders against a `TestServer` without a visible window or display server.

Four architectural layers cooperate to make an ordinary .NET test host behave like a controlled Vintage Story server:

1. **Runtime environment adaptation**: Vintage Story expects to execute from its installation directory alongside `Lib/`, `Mods/`, `assets/`, and a writable user data folder. A test runner executes from a test project's build folder instead. This layer redirects assembly loading, native libraries, base assets, and runtime data paths. Vintage Story and mods may still write files under `GamePaths.DataPath` (for example, `Logs/` or mod scratch files), so StoryTest redirects those writes into a disposable folder inside the test output directory that is deleted on `Dispose()`, keeping both the game install and your real Vintage Story data folder (such as `~/.config/VintagestoryData/`) untouched.
2. **Server lifecycle control**: A standalone server runs continuously against wall-clock time until stopped externally. Unit tests need fast startup, deterministic tick and chunk stepping, and leak-free teardown within milliseconds. This layer intercepts server boot before configuration begins, drives ticks and chunk I/O synchronously during tests, and joins background threads cleanly on disposal.
3. **Subsystem substitution and filtering**: Real Vintage Story subsystems write savegames and config files to disk, contact external servers, and load tens of thousands of vanilla assets. This layer swaps incompatible subsystems for in-memory fakes. It also filters optional server systems, built-in `ModSystem`s, threads, and vanilla assets according to the selected tier.
4. **Engine internals access**: Much of Vintage Story's server orchestration and subsystem wiring is `private` or `internal` inside `VintagestoryLib`. This layer presents a typed surface (`src/extensions/`) over those members. Keeping reflection isolated behind typed wrappers keeps fakes readable and eases upgrades across Vintage Story releases.

---

## 2. Runtime Environment Adaptation

### What Vintage Story Expects

When Vintage Story starts normally, the server executable runs from the installation root alongside `Lib/`, `Mods/`, and `assets/`. Three engine mechanisms depend on that directory layout:

- **Managed assembly probing**: `ServerProgram.Main` registers Vintage Story's `AssemblyResolver`, which probes `Binaries`, `Binaries/Lib`, `BinariesMods`, and `DataPathMods`—all rooted at `AppDomain.CurrentDomain.BaseDirectory`. Inside a .NET test host, `BaseDirectory` points to the test output folder (such as `test/bin/Debug/net10.0/`). That folder lacks `Lib/` and `Mods/` when mods mark Vintage Story references `Private="false"`.
- **Native library resolution**: Managed assemblies shipped with the game (such as `VintagestoryLib` and `cairo-sharp`) call native shared libraries via Platform Invoke (P/Invoke). When MSBuild copies a managed DLL into the test output folder, .NET searches for native binaries beside that copy instead of `$(VINTAGE_STORY)`. In addition, `ZstdNative`'s static constructor registers its own `DllImportResolver` on `VintagestoryLib` against `BaseDirectory`. Because .NET allows only one resolver per assembly, registering a competing resolver first breaks `ZstdNative`.
- **Base assets and runtime data paths**: `GamePaths`'s static constructor derives `GamePaths.AssetsPath` from `BaseDirectory`. Separately, `ServerProgram` directs `GamePaths.DataPath` to a persistent user folder (defaulting to `~/.config/VintagestoryData/`). Subsystems such as `MagicNum`, `PlayerDataManager`, `ServerSystemMacros`, `ModLoader`, `ModConfig`, and loggers read and write files under that path.

### How StoryTest Adapts the Environment

StoryTest satisfies those three expectations before `ServerMain` initializes, using three cooperating mechanisms:

- **Managed assembly resolution ([AddVintageStoryPath.cs](../src/AddVintageStoryPath.cs))**: A `[ModuleInitializer]` runs before any test executes and subscribes to `AssemblyResolve` so missing managed dependencies fall back to `$(VINTAGE_STORY)`, `Lib/`, and `Mods/`. Before server construction, `TestServer` validates that `VINTAGE_STORY` points to a folder containing `VintagestoryAPI.dll` and `assets/`, throwing an actionable `InvalidOperationException` if misconfigured.
- **Native library resolution ([AddVintageStoryPath.cs](../src/AddVintageStoryPath.cs))**: Whenever a loaded assembly mirrors one in `$(VINTAGE_STORY)`, StoryTest attaches a `DllImportResolver` so P/Invoke calls search `$(VINTAGE_STORY)` instead of the test build folder. That resolver uses .NET's `AssemblyDependencyResolver`, which checks `.deps.json` manifests and falls back to the target assembly's directory (so libraries like `SkiaSharp.dll` find `libSkiaSharp` in `$(VINTAGE_STORY)/Lib/` automatically). Two Vintage Story packaging quirks require extra handling:
  - *Windows DLL names on Linux and macOS*: Vintage Story's bundled `cairo-sharp` assembly imports the Windows library name `libcairo-2`, and the game does not bundle native Cairo on Linux or macOS. That binding relied on legacy Mono `.dll.config` XML files to rename the library on Unix, which modern .NET ignores. StoryTest maps `libcairo-2` to the system-installed Linux and macOS shared-library names (`libcairo.so.2` and `libcairo.2.dylib`).
  - *Assemblies with built-in resolvers*: .NET permits only one `DllImportResolver` per assembly, and two bundled libraries register their own in static constructors. Those are `VintagestoryLib` (via `ZstdNative`) and `OpenTK.Windowing.GraphicsLibraryFramework` (via `GLFWNative`, OpenTK's wrapper for the native Graphics Library Framework, GLFW). StoryTest skips attaching a competing resolver to both assemblies. Instead, it temporarily points `APP_CONTEXT_BASE_DIRECTORY` (the runtime setting behind `AppDomain.CurrentDomain.BaseDirectory`) at `$(VINTAGE_STORY)` while `ZstdNative` initializes, and preloads Vintage Story's bundled GLFW binary before `GLFWNative` runs so the OS dynamic loader reuses the already-loaded module.
- **Asset and runtime path isolation ([TestServer.cs](../src/TestServer.cs), [TestServerScope.cs](../src/TestServerScope.cs), [TestLogger.cs](../src/TestLogger.cs))**: `TestServer` redirects `GamePaths.AssetsPath` to `$(VINTAGE_STORY)/assets`, and the `TestServerScope` singleton points `GamePaths.DataPath` at `<BaseDirectory>/storytest-data/`. Storing scratch data inside the gitignored build output directory avoids littering `/tmp` or modifying `~/.config/VintagestoryData/`. Because `GamePaths.DataPath` and `ServerMain.Logger` are process-global statics, `TestServerScope` coordinates overlapping instances behind a lock. Concurrent servers share the active data folder, disposing an earlier server restores `ServerMain.Logger` to a surviving server, and only the last disposal restores `GamePaths.DataPath` and deletes `<BaseDirectory>/storytest-data/`. By default, `ServerOptions.Logger` uses `TestLogger`, which captures log entries in memory without writing files and supports optional retroactive replay via either a generic `Action<string>` writer (`EnableOutput`) or runtime-detected static test-framework contexts (`EnableTestContextLogging` for MSTest, NUnit, xUnit v3, and TUnit).

---

## 3. Server Lifecycle Control

### What Vintage Story Expects

A production server moves through three lifecycle stages orchestrated by `ServerProgram` and `ServerMain`.

**Startup and phase progression**: `ServerProgram` sets up loggers, runs early language preloading, constructs `ServerMain`, and calls `ServerMain.Launch()`. Inside `Launch()`, `ServerMain` instantiates all 33 core `ServerSystem`s and 5 core threads (`chunkdbthread`, `CompressChunks`, `Relight`, `ServerBlockTicks`, `UdpSending`) internally.

`Launch()` then steps through nine ordered lifecycle phases:

1. `Start`
2. `Initialization` (initializes core `ServerSystem`s)
3. `Configuration` (loads server config and opens the savegame)
4. `LoadAssets` (loads mods, built-in `ModSystem`s, and asset origins)
5. `AssetsFinalize` (finalizes loaded assets and registries)
6. `LoadGamePre` (runs `OnBeginModsAndConfigReady` across systems)
7. `GameReady` (passes `SaveGameData` to systems)
8. `WorldReady` (followed by worldgen startup and queueing the async asset-packet build on `TyronThreadPool`)
9. `RunGame` (followed immediately by starting every thread in `Serverthreads`)

Out of all 33 core systems, `HeartbeatSystem` is the only one that `Launch()` preserves when already assigned (a holdover from standby mode), leaving no other pre-`Initialization` configuration hook.

**Continuous main loop and async chunk I/O**: After launch, `ServerProgram` drives `ServerMain.Process()` against a wall-clock `Stopwatch` while `chunkdbthread` loads and saves chunks asynchronously.

**Shutdown and disposal**: On exit, `ServerProgram` calls `ServerMain.Stop()` followed by `ServerMain.Dispose()`. `Stop()` enters `Shutdown`, signals server threads to exit, and polls them inside a loop with a built-in 520 ms minimum delay. `Dispose()` then disposes systems and clears static `ServerMain.Logger` without waiting for the background asset-packet builder to finish logging.

### How StoryTest Controls the Lifecycle

[TestServer](../src/TestServer.cs) mirrors `ServerProgram`'s setup where possible and replaces only the parts that block fast, deterministic tests.

**Launch interception**: Before calling real `Server.Launch()`, `TestServer` assigns `FakeServerSystemHeartbeat` to `ServerMain.HeartbeatSystem`. StoryTest targets `HeartbeatSystem` specifically for two reasons. First, it is the only system `Launch()` checks for `null` before overwriting, making it the sole hook point after `Systems` is populated and before `Configuration` runs. Second, replacing it disables the real heartbeat's master-server HTTP requests.

At `Initialization`, the fake's callback substitutes required fakes, filters `Server.Systems` (enabling all 32 safe core systems by default via `DenySystems = [typeof(ServerSystemUpnp)]`), and strips dedicated threads whose owning system was excluded (`Relight`, `CompressChunks`, `ServerBlockTicks`, `UdpSending`, `chunkdbthread`). It also replaces denied systems inside the array currently iterated by `EnterRunPhase` and inside `ChunkServerThread.serversystems` with no-op stubs (see Section 4). At `RunGame`—just before threads start—a second callback drops remaining threads (including mod-added threads) when `Options.StartServerThreads` is `false`. `FakeServerSystemModHandler` also overrides `OnBeginConfiguration` to skip offline ModDB HTTP safety-list fetches, and omits `BaseDirectory/..` from `ModLoader` search paths (logging a notification instead of a spurious missing-`modinfo.json` error) when `modinfo.json` is absent.

**Deterministic stepping and fake players**: Rather than racing wall-clock timers or background chunk workers, `TestServer` exposes synchronous test helpers:

- **Chunk operations (`SetChunkDBThreadPaused`, `LoadChunksInline`, `SaveGameInline`, `RunMainTasksUntil`)**: Pause `chunkdbthread` and invoke Vintage Story's own chunk-supply, autosave, database-save, and main-thread task steps inline on the test thread.
- **Tick stepping (`StepTicks`)**: Calling `ServerMain.Process()` directly in a test sleeps on wall-clock time (and skips ticks when elapsed wall-clock time is zero). `TestServer` stops `ServerMain.totalUnpausedTime` once launch finishes so `World.ElapsedMilliseconds` does not drift in wall-clock time; `StepTicks` then advances `totalUnpausedTime` by exact simulated milliseconds (for AI cooldowns and timers) alongside server ticks, game-tick events, and main-thread queues.
- **Offline and online fake players (`GetOrAddPlayer`, `ConnectPlayer`, `DisconnectPlayer`)**: `GetOrAddPlayer` creates an offline `ServerPlayer` via `ConnectedClient.Initialise()` and `LoadOrCreatePlayerData()`. `ConnectPlayer` spawns the player's entity at the requested position and invokes Vintage Story's real `HandleRequestJoin`, `HandleClientLoaded`, and `HandlePlayerReady` handlers (firing `OnPlayerJoin`, `OnPlayerJoinPost`, `PlayerJoin`, `PlayerCreate`, `PlayerNowPlaying`, and `PlayerReady`). `DisconnectPlayer` fires `PlayerLeave` and calls `ServerMain.DisconnectPlayer` (firing `PlayerDisconnect` and `OnPlayerDisconnect`, despawning the entity, and clearing `player.Client`).

**Fast, race-free teardown**: `TestServer.Dispose()` is idempotent (preventing double-disposal errors in mod systems such as `PathfindingAsync`) and replaces `ServerMain.Stop()`'s 520 ms polling loop with four deterministic steps:

1. Wait for the background asset-packet builder task to finish completely (not merely publish its packet buffer), closing the race where disposal nulls `ServerMain.Logger` mid-log.
2. Mark the server stopped in hard-exit mode (skipping save-on-shutdown), ensure `ServerMain.Logger` is active, and enter `Shutdown`.
3. Cancel this server's per-instance `ServerThreadsCts`, join each live thread (up to 1 second each), invoke `ShutDown()` on this server's `ServerThreadLoops` (avoiding process-global `ServerThread.shouldExit` so concurrent `TestServer` instances keep running), and enter `Exit`.
4. Dispose `ServerMain` and release the active-server scope so shared static state cleans up only when the final server exits.

---

## 4. Subsystem Substitution Patterns

Every fake in StoryTest keeps as much real Vintage Story code running as possible and overrides only the specific methods or hooks that fail in unit tests. StoryTest never uses Harmony patching; instead, because Vintage Story's types vary in visibility and wiring, five substitution patterns cover all fakes:

- **Direct subclassing**: When a target class (such as `ServerSystemHeartbeat`, `NetConnection`, or `NetClient`) is `public`, the fake inherits from it and overrides only the incompatible hooks. Unaffected lifecycle methods stay inherited.
- **Delegation wrapping**: Vintage Story's base class `ServerSystem` is `public`, but concrete core systems such as `ServerSystemLoadAndSaveGame` are `internal` in `VintagestoryLib`, so StoryTest cannot inherit from them directly. Instead, [ForwardServerSystem](../src/ForwardServerSystem.cs) inherits from the `public` base class `ServerSystem`, holds the real `internal` instance in a field, and forwards every virtual lifecycle and tick method to it. A fake (such as `FakeServerSystemLoadAndSaveGame`) then subclasses `ForwardServerSystem` and overrides only the incompatible hooks. When needed, it calls private helpers on the wrapped instance via reflection and rewires engine references (such as the chunk thread's system list) to itself. [ForwardClientPlatform](../src/ForwardClientPlatform.cs) uses the same delegation pattern to wrap `sealed` `ClientPlatformWindows` behind `ClientPlatformAbstract`, and [FakeClientPlatform](../src/FakeClientPlatform.cs) subclasses it to stub OpenAL audio and guard uninitialized platform hooks.
- **Interface implementation**: When Vintage Story already abstracts a dependency behind an interface (`IGameDbConnection`), StoryTest implements that interface in memory. It then assigns the implementation to the existing field without modifying calling code.
- **Interface decoration**: When Vintage Story holds a list of interface instances (such as `IAssetOrigin` in `CustomModOrigins`), StoryTest wraps each instance in a decorator (`FilterOrigin`). The decorator intercepts calls and delegates allowed work to the wrapped origin.
- **Initialization-loop replacement**: `ServerMain.EnterRunPhase(EnumServerRunPhase.Initialization)` copies `Server.Systems` into a local array reference before iterating over it. When that loop reaches `FakeServerSystemHeartbeat` (index 27 of 33), assigning a filtered array to `Server.Systems` stops denied systems from running in later phases. However, the active `foreach` loop keeps iterating over the original array. Five systems sit after `HeartbeatSystem`—including `ServerUdpNetwork` (index 30), whose `OnBeginInitialization()` starts physics threads and crashes if Tier 1 excluded `ServerSystemEntitySimulation`. Overwriting each denied entry inside that original array (and inside `ChunkServerThread.serversystems`) with [NoOpServerSystem](../src/NoOpServerSystem.cs) (whose `OnBeginInitialization()` does nothing) lets the active loop finish safely without initializing denied systems.

**Preserving `ServerMain` state during construction**: Some Vintage Story constructors mutate shared `ServerMain` state as a side effect. For example, `ServerSystemModHandler`'s constructor runs `server.api = new ServerCoreAPI(server)`. By the time StoryTest substitutes `FakeServerSystemModHandler` during `Initialization`, other core systems (such as `ServerSystemCommands` and `ServerSystemAutoSaveGame`) have already registered chat commands and cached references on the original `ServerCoreAPI`. Letting the base constructor replace `ServerMain.api` with a blank instance would discard those registrations and split `ServerMain.api` from what earlier systems hold. StoryTest therefore makes the fake's constructor `private` and exposes a static `Install(...)` factory that saves `ServerMain.api` before construction and restores it afterward in straight-line code.

---

## 5. Catalog of Fake Subsystems

Each fake class documents its full specification in XML doc comments so details stay next to the code. Those comments state which real system it replaces, whether it is required or optional, what it does, and which unit tests fail with the real system. Tier 0 (`ValidateJsonFiles` / `ResolvePaths`) does not construct a `TestServer` and uses none of these fakes.

| Fake Class | Real Vintage Story Type Replaced | Required By Tier | Pattern |
| --- | --- | --- | --- |
| [FakeServerSystemHeartbeat](../src/FakeServerSystemHeartbeat.cs) | `ServerSystemHeartbeat` | Required in Tiers 1–5 | Direct subclassing |
| [FakeServerSystemLoadConfig](../src/FakeServerSystemLoadConfig.cs) | `ServerSystemLoadConfig` | Required in Tiers 1–5 | Direct subclassing |
| [FakeServerSystemModHandler](../src/FakeServerSystemModHandler.cs) | `ServerSystemModHandler` | Required in Tiers 1–5 (delegates shared mod discovery, built-in loading, and asset filtering to [ModLoaderHelper](../src/ModLoaderHelper.cs)) | Direct subclassing |
| [FakeServerSystemLoadAndSaveGame](../src/FakeServerSystemLoadAndSaveGame.cs) | `ServerSystemLoadAndSaveGame` (`internal`) | Required in Tiers 1–5 | Delegation wrapping |
| [FakeGameDbConnection](../src/FakeGameDbConnection.cs) | `SQLiteDbConnectionv2` (`IGameDbConnection`) | Required in Tiers 1–5 (via `FakeServerSystemLoadAndSaveGame`) | Interface implementation |
| [FilterOrigin](../src/FilterOrigin.cs) | `IAssetOrigin` (vanilla `CustomModOrigins`) | Required in Tiers 1–3 (filters vanilla assets); pass-through in Tiers 4–5 (`DisallowByDefault = false`) | Interface decoration |
| [NoOpServerSystem](../src/NoOpServerSystem.cs) | Disallowed `ServerSystem` slots in `Systems` and `ChunkServerThread.serversystems` | Required in Tiers 1–5 (replaces denied systems: 21 in Tier 1; `ServerSystemUpnp` in Tiers 2–5) | Initialization-loop replacement |
| [MockNetConnection](../src/MockNetConnection.cs) | `TcpNetConnection` / `DummyNetConnection` | Optional in Tiers 2–5 (default loopback connection for `ConnectPlayer`; dispatches non-ping packets to `PacketReceived` and ping packets to `PingPacketReceived`, which defaults to auto-reply and can be set to `null`) | Direct subclassing |
| [MockNetServer](../src/MockNetServer.cs) | `TcpNetServer` / `DummyTcpNetServer` | Optional in Tiers 2–5 (installed on `MainSockets[0]` to receive `MockNetConnection.SendToServer` packets) | Direct subclassing |
| [NoopUdpNetServer](../src/NoopUdpNetServer.cs) | `UdpNetServer` / `DummyUdpNetServer` | Optional in Tiers 2–5 (installed on `UdpSockets[0..1]` so `ServerUdpNetwork.OnPlayerDisconnect` succeeds without real UDP sockets) | Direct subclassing |
| [MockNetClient](../src/MockNetClient.cs) | `TcpNetClient` / `DummyTcpNetClient` | Internal client loopback transport (pairs with `MockNetConnection`) | Direct subclassing |
| [NoopUdpNetClient](../src/NoopUdpNetClient.cs) | `UdpNetClient` (`UNetClient`) | Stubs client User Datagram Protocol (UDP) sockets | Direct subclassing |
| [FakeClientPlatform](../src/FakeClientPlatform.cs) | `ClientPlatformWindows` (`sealed`) | Required for headless `TestClient` (via [ForwardClientPlatform](../src/ForwardClientPlatform.cs); stubs OpenAL audio and guards null `crashreporter`/`XPlatInterface`) | Delegation wrapping |
| [FakeClientSystemModHandler](../src/FakeClientSystemModHandler.cs) | `SystemModHandler` | Required for headless `TestClient` (delegates client mod discovery, built-in loading, and asset filtering to [ModLoaderHelper](../src/ModLoaderHelper.cs)) | Direct subclassing |

---

## 6. Asset Origins & Startup Performance

### How Vintage Story Loads Assets

`AssetManager` layers assets from three distinct origins during `LoadAssets`:

1. **`GameOrigin` (`$(VINTAGE_STORY)/assets/game/`)**: ~525 core assets (`shapes/block/basic/cube.json`, `textures/unknown.png`, `textures/environment/sunlight.png`, base configs, and `entities/humanoid/player.json`).
2. **`CustomModOrigins` (`$(VINTAGE_STORY)/assets/survival/`, plus `$(VINTAGE_STORY)/assets/creative/` when `LoadCreativeMod` is `true`)**: ~20,000 vanilla content files (~14,091 blocks, ~4,469 items, 820 entities, 1,152 grid recipes, plus shapes, textures, and worldgen configs).
3. **`CustomAppOrigins`**: Unpacked mod directories discovered by `ServerOptions.ResolvePaths()`.

### How StoryTest Keeps Startup Fast

StoryTest leaves `GameOrigin` and `CustomAppOrigins` unfiltered so core engine files and every asset belonging to the mod under test always load. Vanilla `CustomModOrigins` are wrapped in `FilterOrigin`, which leaves `worldproperties` and `config` open and filters all other categories against `ServerOptions` allowlists when `DisallowByDefault` is `true`.

Two design choices account for StoryTest's fast warm boot speed compared to earlier prototypes (~350–550 ms):

- **Empty-allowlist short-circuiting**: When a category's allowlist is empty, `FilterOrigin` returns an empty list immediately instead of scanning ~20,000 disallowed survival files. That cuts `AssetManager.AddExternalAssets` from ~273 ms to ~5 ms.
- **Leak-free thread teardown**: Stopping and joining `Serverthreads` on disposal prevents a 9-thread-per-server leak. Without that fix, process thread counts grew from 42 to 124 and warm startup degraded past 2,000 ms across repeated runs.

### Measured Cold vs. Warm Startup Timings

A **cold launch** is the first `TestServer` in a fresh .NET process, paying one-time Just-In-Time (JIT) compilation, assembly loading, and static initialization overhead. Subsequent **warm launches** in the same process run roughly 3–8× faster in filtered tiers (and ~1.7–2× faster in Tiers 4–5, where parsing 14,091 blocks, 4,469 items, and standard terrain worldgen dominate CPU time). Warm averages below come from 6 interleaved rounds for Tiers 1–3, 3 rounds for Tier 4, and 2 rounds for Tier 5 after 1 warmup on the same Linux workstation against Vintage Story v1.22.7; the upper bound reflects early warm runs before .NET tiered JIT recompilation settles.

| Preset | Cold First Launch | Warm Launch Avg (Range) | Warm Teardown | Core `ServerSystem`s (+ Async) | Background Threads | Active Vanilla `ModSystem`s |
| --- | --- | --- | --- | --- | --- | --- |
| `ServerOptions.AssetsOnly()` (Tier 1) | ~740 ms | **~90 ms** (66–130 ms) | ~42 ms | 12 (+ 0 async) | 0 | 91 (`VSEssentials` 23, `VSSurvivalMod` 68) |
| `ServerOptions.EmptyWorld()` (Tier 2) | ~920 ms | **~160 ms** (98–230 ms) | ~36 ms | 32 (+ 2 async = 34) | 7 | 99 (`VSEssentials` 28, `VSSurvivalMod` 71) |
| `ServerOptions.SuperflatWorld(false)` (Tier 3) | ~2.0 s | **~670 ms** (563–917 ms) | ~10 ms | 32 (+ 2 async = 34) | 7 | 125 (`VSEssentials` 45, `VSSurvivalMod` 76, `VSCreativeMod` 4) |
| `ServerOptions.SuperflatWorld(true)` (Tier 4) | ~12.0 s | **~6.1 s** (5.9–6.5 s) | ~40 ms | 32 (+ 2 async = 34) | 7 | 125 (`VSEssentials` 45, `VSSurvivalMod` 76, `VSCreativeMod` 4) |
| `ServerOptions.StandardWorld(seed)` (Tier 5) | ~22.7 s | **~13.6 s** (13.4–13.8 s) | ~10 ms | 32 (+ 2 async = 34) | 7 | 125 (`VSEssentials` 45, `VSSurvivalMod` 76, `VSCreativeMod` 4) |

---

## 7. Server Subsystem & Vanilla `ModSystem` Architecture

### Core `ServerSystem` Dependency Graph and Tier Mapping

`ServerMain.Launch()` instantiates 33 core `ServerSystem`s in fixed order. StoryTest enables all 32 safe core systems by default—excluding only `ServerSystemUpnp`, which performs Universal Plug and Play (UPnP) router port forwarding.

Tier 2 (`EmptyWorld`) excludes survival terrain worldgen and `VSCreativeMod`. Its extra startup time over Tier 1 (`AssetsOnly`, see Section 6) comes mainly from the 20 additional core `ServerSystem`s and 8 extra runtime `ModSystem`s (such as `WeatherSystemServer` and `PathfindingAsync`).

Two internal dependencies constrain which core systems can run together:

- `ServerSystemBlockSimulation` (`OnBeginConfiguration`) looks up the `debug` chat command and therefore requires `ServerSystemCommands`.
- `ServerUdpNetwork` owns `PhysicsManager` and has a two-way dependency with `ServerSystemEntitySimulation`: `ServerUdpNetwork.OnBeginInitialization` looks up `ServerSystemEntitySimulation` and assigns `es.physicsManager` (throwing if missing), while `ServerSystemEntitySimulation` dereferences `physicsManager` and `server.ServerUdpNetwork.physicsManager`.

The 33 core `ServerSystem`s fall into four groups across tiers:

- **Faked (4 systems — Tiers 1–5, `public` / `internal`)**:
  - **Role in StoryTest**: Replace master-server HTTP, binary path / ModDB fetch / asset filtering, SQLite `.vcdbs`, and disk `serverconfig.json`.
  - **Systems**: `FakeServerSystemHeartbeat`, `FakeServerSystemModHandler`, `FakeServerSystemLoadAndSaveGame`, `FakeServerSystemLoadConfig`.
- **Denied by default (1 system — `public`)**:
  - **Role in StoryTest**: Performs UPnP router port forwarding; excluded in all tiers.
  - **Systems**: `ServerSystemUpnp`.
- **Native — Tier 1 (`AssetsOnly`) + Tiers 2–5 (8 systems — mixed `public` and `internal`)**:
  - **Role in StoryTest**: Zero extra threads when `ServerBlockTicks` is stripped in Tier 1. `ServerSystemCalendar` and `ServerSystemBlockSimulation` initialize `GameWorldCalendar`, run `OnLoadedNative`, and resolve real drops, smelting, nutrition, and transition stacks.
  - **Systems**: `ServerSystemCalendar`, `ServerSystemCommands`, `ServerSystemBlockSimulation`, `ServerSystemRemapperAssistant`, `ServerSystemBlockIdRemapper`, `ServerSystemItemIdRemapper`, `ServerSystemEntityCodeRemapper`, `ServerSystemMonitor`.
- **Native — Tiers 2–5 (`EmptyWorld`, `SuperflatWorld(false)`, `SuperflatWorld(true)`, `StandardWorld(seed)`, and `new ServerOptions()`) (20 systems — mixed `public` and `internal`)**:
  - **Role in StoryTest**: Provide chat commands, inventories, `PhysicsManager` entity physics, chunk compression/unloading, and optional relighting. Two `ServerSystemAsync` entries (`ai-pathfinding`, `CheckLeafDecay`) append at runtime via `AddServerThread`, bringing runtime `Server.Systems.Length` to 34 (33 without relight).
  - **Systems**: `ServerSystemClientAwareness`, `ServerSystemNotifyPing`, `ServerSystemKickAfkPlayers`, `PlayerAntiAbuseMonitor`, `ServerySystemPlayerGroups`, `ServerSystemEntitySimulation`, `CmdPlayer`, `ServerSystemInventory`, `ServerSystemAutoSaveGame`, `ServerSystemCompressChunks`, `ServerSystemSupplyChunks`, `ServerSystemSupplyChunkCommands`, `ServerSystemRelight`, `ServerSystemSendChunks`, `ServerSystemUnloadChunks`, `ServerSystemMacros`, `ServerSystemEntitySpawner`, `ServerSystemWorldAmbient`, `ServerUdpNetwork`, `ServerSystemBlockLogger`.

Because 9 native core systems are `internal` in `VintagestoryLib`, the `ServerOptions` factory methods configure `AllowSystems` and `DenySystems` differently by tier:

- `new ServerOptions()`, `ServerOptions.EmptyWorld()`, `ServerOptions.SuperflatWorld(false)`, `ServerOptions.SuperflatWorld(true)`, and `ServerOptions.StandardWorld(seed)` leave `AllowSystems` empty and set `DenySystems = [typeof(ServerSystemUpnp)]`. All 32 safe core systems (including internal ones) start by default, while callers can still exclude public systems (such as `ServerSystemRelight`) via `DenySystems`.
- `ServerOptions.AssetsOnly()` flips to an explicit allowlist with `DenySystems = [typeof(ServerSystem)]` and only Tier 1's 12 core systems in `AllowSystems`. Internal systems like `ServerSystemCalendar` and `ServerSystemCommands` are resolved by name via reflection.

### Built-In `ModSystem` Dependency Graph (`VSEssentials`, `VSSurvivalMod`, `VSCreativeMod`)

Vintage Story v1.22.7 instantiates **125** server-side `ModSystem`s across its three built-in mods: **45** in `VSEssentials`, **76** in `VSSurvivalMod`, and **4** in `VSCreativeMod`. Startup latency in `SuperflatWorld(true)` is driven by asset volume across 14,091 blocks and 4,469 items (during a cold Tier 4 launch, `ModRegistryObjectTypeLoader` takes ~6.8 s and `RecipeLoader` takes ~1.1 s). The other 123 `ModSystem`s combined take ~40 ms on filtered assets.

Four `ModSystem` dependency groups determine what each tier includes:

- **Core content, recipes & gameplay (91 systems — Tiers 1–5)**:
  - **Assemblies & key systems**: `VSEssentials` (23): `Core`, `ModRegistryObjectTypeLoader`, `ModJsonPatchLoader`, `RoomRegistry`, `POIRegistry`, `PathfindSystem`, `EntityPartitioning`, `ClothManager`, `ModSystemItemRendererOptimizer`, etc. `VSSurvivalMod` (68): `SurvivalCoreSystem`, `RecipeRegistrySystem`, `RecipeLoader`, `CharacterSystem`, `MechanicalPowerMod`, `ModSystemBlockReinforcement`, `ModTemperature`, `SystemTemporalStability`, `ModSystemRifts`, etc.
  - **Dependencies**: Safe with zero background threads and zero logged errors on filtered assets.
- **Background-thread, map & weather systems (8 systems — Tiers 2–5, denied in Tier 1 `AssetsOnly`)**:
  - **Assemblies & key systems**: `VSEssentials` (5): `PathfindingAsync` (`ai-pathfinding` thread), `LeafBlockDecay` (`CheckLeafDecay` thread), `WorldMapManager` (`mapLayerGenThread`), `WeatherSystemServer`, `WeatherSystemCommands`. `VSSurvivalMod` (3): `ModSystemOreMap`, `ModSystemEntityOwnership`, `ModSystemFireFromLightning`.
  - **Dependencies**: `ModSystemOreMap` and `ModSystemEntityOwnership` call `WorldMapManager.RegisterMapLayer`; `WeatherSystemCommands` and `ModSystemFireFromLightning` dereference `WeatherSystemServer`. Denying all 8 keeps Tier 1 strictly zero-thread and zero-error.
- **Standard-terrain survival worldgen & dependents (22 systems — Tiers 3–5, denied by default in Tiers 1–2)**:
  - **Assemblies & key systems**: `VSEssentials` (17): 14 `ModStdWorldGen` subclasses (`GenTerra`, `GenCaves`, `GenDeposits`, `GenStructures`, `GenHotSprings`, `GenBlockLayers`, `GenVegetationAndPatches`, etc.), `GenMaps`, `GenLightSurvival`, `WgenCommands`. `VSSurvivalMod` (5): 3 `ModStdWorldGen` subclasses (`GenDevastationLayer`, `GenDungeons`, `GenStoryStructures`), `ModSystemDevastationEffects`, `WgenCommandsExt`.
  - **Dependencies**: `ModSystemDevastationEffects` requires `GenDevastationLayer`'s `"devastation"` channel; `WgenCommands`/`WgenCommandsExt` depend on `GenStructures`/`GenMaps`/`GenDeposits`. Under Tier 2's empty worldgen allowlist, 9 of these generators throw missing `worldgen/*.json` exceptions while doing nothing on `superflat` worlds. Under Tier 3's minimal 13-block / 22-item / 8-worldgen allowlist (`SuperflatWorld(false)`), all 22 initialize cleanly with zero errors and zero warnings alongside `VSCreativeMod`.
- **Creative mod & superflat terrain (4 systems — Tiers 3–5 via `ServerOptions.LoadCreativeMod = true`)**:
  - **Assemblies & key systems**: `VSCreativeMod` (4): `Core`, `GenBlockLayersFlat`, `GenLightCreative`, `WorldEdit`.
  - **Dependencies**: `GenBlockLayersFlat.loadGamePre()` requires `worldgen/layers.json` plus claystone and soil blocks, so `LoadCreativeMod` defaults to `false` in Tiers 1–2. In Tiers 3 and 4, it generates real superflat layers (`rock-claystone`, `soil-medium-none`, `soil-medium-normal`) with zero errors; Tier 5 switches `WorldType` to `"standard"` to run standard survival worldgen instead.

### Engine Invariants Shaping StoryTest's Design

Four non-obvious Vintage Story invariants dictate specific guards in `TestServer` and its fakes:

- **Single `OnLoadedNative` invocation**: `ServerSystemBlockSimulation` calls `OnLoadedNative` on every block and item during `OnBeginModsAndConfigReady`. Calling it a second time crashes `CollectibleBehaviorArtPigment` (which nulls a temporary material array on first load). `TestServer` therefore runs its manual fallback only when custom `ServerOptions` exclude `ServerSystemBlockSimulation` (and similarly skips manual `GameCalendar` creation when `ServerSystemCalendar` is active).
- **Live player tracking for entity physics**: `PhysicsManager` skips physics ticks for any entity with zero tracking players, even when marked `AlwaysActive`. Simulating gravity or item pickup therefore requires an online `ConnectedClient` with initialized player data, a loopback network connection (`MockNetConnection`), and a spawned player entity. That player entity also needs a `"playerUID"` watched attribute so `EntityPlayer` inventory slots resolve; `TestServer.ConnectPlayer` encapsulates this setup.
- **Empty `"superflat"` worldgen handler**: When Tier 2 (`EmptyWorld()`) excludes standard survival worldgen and `VSCreativeMod`, `ServerEventAPI.TriggerInitWorldGen` logs an error if no handler exists for `"superflat"`. `FakeServerSystemLoadAndSaveGame` pre-creates an empty `"superflat"` handler whenever `createEmptySuperflatHandler` is `true` (`!Options.LoadCreativeMod` — `true` in Tier 2, `false` in Tiers 3–5) so `TriggerInitWorldGen()` does not log a missing-worldgen error in Tier 2 while missing generators still surface as errors in Tiers 3–5.
- **Conditional mod search path**: Passing `BaseDirectory/..` to `ModLoader` when `BaseDirectory` contains no `modinfo.json` (as in StoryTest's own self-tests) logs a spurious missing-`modinfo.json` error. `FakeServerSystemModHandler` omits that search path and logs a notification instead.

---

## 8. Headless Client Overview (`TestClient`)

[TestClient](../src/TestClient.cs) hosts a real `ClientMain` (`ICoreClientAPI`) inside the test process without opening a visible window or requiring a physical GPU or audio device. To reuse Vintage Story's real asset-loading path rather than writing a separate parser, `TestClient` always pairs with an explicit `TestServer`. In Vintage Story itself, block and item JSON files (`blocktypes/*.json`, `itemtypes/*.json`) are loaded exclusively on the server (`EnumAppSide.Server`). That server-side step applies JSON patches and expands `*ByType` variant rules before sending the resolved catalog to `ClientMain` inside `Packet_ServerAssets`.

Running real client code inside a unit test requires four headless pieces:

1. **Offscreen OpenGL and window shell ([HeadlessGlContext.cs](../src/HeadlessGlContext.cs))**: Provides framebuffer `0` and a lightweight `GameWindowNative` without a desktop display server (Mesa EGL surfaceless pbuffer with a GLFW `Platform.Null` shell on Linux; a hidden GLFW window on Windows and macOS).
2. **Muted audio ([FakeClientPlatform.cs](../src/FakeClientPlatform.cs))**: Wraps `ClientPlatformWindows` via `ForwardClientPlatform` to stub OpenAL audio handles with `NoopLoadedSound` and guard uninitialized `crashreporter` and `XPlatInterface` hooks.
3. **Controlled lifecycle and system filtering ([TestClient.cs](../src/TestClient.cs), [FakeClientSystemModHandler.cs](../src/FakeClientSystemModHandler.cs))**: Stops the 8 idle `ClientThread` workers started by `ClientMain.Start()`, replaces `SystemModHandler` with `FakeClientSystemModHandler`, removes systems excluded by `ClientOptions.AllowSystems` and `DenySystems` along with their tick listeners and renderers, and resets client-wide statics on disposal.
4. **In-memory asset and atlas loading**: `TestClient` feeds `TestServer`'s in-memory `Packet_ServerIdentification`, `Packet_ServerLevelProgress` (`PercentComplete = 100`), `Packet_WorldMetaData`, and `Packet_ServerAssets` directly into `ClientSystemStartup`'s real packet handlers (running `ScreenManager.CatalogSounds(null)` and `ModRunPhase.Normal` in between). Vintage Story's unmodified `HandleServerAssets_Initial()` then loads `BlockAtlasManager`, `ItemAtlasManager`, `EntityAtlasManager`, biome/seasonal colormaps, and block/item meshes in parallel—automatically scoped by `FilterOrigin` and `ClientOptions.AllowedShapeFiles`/`AllowedTextureFiles`. `RunMainTasksUntil` pumps `ClientMain.ExecuteMainThreadTasks` until all startup tasks finish, and `TestClient` joins `ClientSystemStartup`'s atlas-collection threads and `SystemMusicEngine`'s threads before returning and on disposal.
