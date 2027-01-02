# StoryTest Internal Architecture & Fake Subsystems

This document is for StoryTest maintainers fixing bugs or adding new Vintage Story subsystem support. For mod-developer usage instructions, see [user-guide.md](user-guide.md).

---

## 1. Architectural Overview

StoryTest runs real Vintage Story server code inside a standard .NET test runner without modifying or recompiling Vintage Story's assemblies. Rather than mocking `ICoreServerAPI` or `IWorldAccessor` from scratch, StoryTest boots a genuine `ServerMain` instance, replaces only the narrow subsystems incompatible with unit tests, and omits unneeded systems and assets for speed. Sections 8–11 extend this selective-substitution model to a headless `ClientMain` ([TestClient](../src/TestClient.cs)) that builds 3D block meshes, packs textures into shared sheets, exchanges in-memory packets with `TestServer`, and renders dialogs to PNG images without a window.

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
| [NoOpServerSystem](../src/NoOpServerSystem.cs) | Disallowed `ServerSystem` slots in `Systems` and `ChunkServerThread.serversystems` | Required in Tiers 1–5 (replaces denied systems: 20 in Tier 1; `ServerSystemUpnp` in Tiers 2–5) | Initialization-loop replacement |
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

1. **`GameOrigin` (`$(VINTAGE_STORY)/assets/game/`)**: ~660 core assets (`shapes/block/basic/cube.json`, `textures/unknown.png`, `textures/environment/sunlight.png`, base configs, and `entities/humanoid/player.json`).
2. **`CustomModOrigins` (`$(VINTAGE_STORY)/assets/survival/`, plus `$(VINTAGE_STORY)/assets/creative/` when `LoadCreativeMod` is `true`)**: ~22,700 vanilla content files (~15,100 blocks, ~5,100 items, ~930 entities, plus grid recipes, shapes, textures, and worldgen configs).
3. **`CustomAppOrigins`**: Unpacked mod directories discovered by `ServerOptions.ResolvePaths()`.

### How StoryTest Keeps Startup Fast

StoryTest leaves `GameOrigin` and `CustomAppOrigins` unfiltered so core engine files and every asset belonging to the mod under test always load. Vanilla `CustomModOrigins` are wrapped in `FilterOrigin`, which leaves `worldproperties` and `config` open and filters all other categories against `ServerOptions` allowlists when `DisallowByDefault` is `true`.

Two design choices account for StoryTest's fast warm boot speed compared to earlier prototypes (~350–550 ms):

- **Empty-allowlist short-circuiting**: When a category's allowlist is empty, `FilterOrigin` returns an empty list immediately instead of scanning ~22,700 disallowed survival files. That cuts `AssetManager.AddExternalAssets` from ~273 ms to ~5 ms.
- **Leak-free thread teardown**: Stopping and joining `Serverthreads` on disposal prevents a 9-thread-per-server leak. Without that fix, process thread counts grew from 42 to 124 and warm startup degraded past 2,000 ms across repeated runs.

### Measured Cold vs. Warm Startup Timings

A **cold launch** is the first `TestServer` in a fresh .NET process, paying one-time Just-In-Time (JIT) compilation, assembly loading, and static initialization overhead. Subsequent **warm launches** in the same process run roughly 3–12× faster in filtered tiers (and ~1.7–2.2× faster in Tiers 4–5, where parsing 15,104 blocks, 5,145 items, and standard terrain worldgen dominate CPU time). Warm averages below come from 6 interleaved rounds for Tiers 1–3, 3 rounds for Tier 4, and 2 rounds for Tier 5 after 1 warmup on the same Linux workstation against Vintage Story v1.23.0-rc.1; the upper bound reflects early warm runs before .NET tiered JIT recompilation settles.

| Preset | Cold First Launch | Warm Launch Avg (Range) | Warm Teardown | Core `ServerSystem`s (+ Async) | Background Threads | Active Vanilla `ModSystem`s |
| --- | --- | --- | --- | --- | --- | --- |
| `ServerOptions.AssetsOnly()` (Tier 1) | ~820 ms | **~65 ms** (41–112 ms) | ~45 ms | 13 (+ 0 async) | 0 | 104 (`VSEssentials` 33, `VSSurvivalMod` 71) |
| `ServerOptions.EmptyWorld()` (Tier 2) | ~1.0 s | **~140 ms** (82–249 ms) | ~49 ms | 32 (+ 2 async = 34) | 7 | 111 (`VSEssentials` 38, `VSSurvivalMod` 73) |
| `ServerOptions.SuperflatWorld(false)` (Tier 3) | ~2.2 s | **~670 ms** (494–1,119 ms) | ~10 ms | 32 (+ 2 async = 34) | 7 | 139 (`VSEssentials` 55, `VSSurvivalMod` 80, `VSCreativeMod` 4) |
| `ServerOptions.SuperflatWorld(true)` (Tier 4) | ~12.1 s | **~5.6 s** (5.4–5.7 s) | ~230 ms | 32 (+ 2 async = 34) | 7 | 139 (`VSEssentials` 55, `VSSurvivalMod` 80, `VSCreativeMod` 4) |
| `ServerOptions.StandardWorld(seed)` (Tier 5) | ~21.4 s | **~12.3 s** (12.2–12.3 s) | ~7 ms | 32 (+ 2 async = 34) | 7 | 139 (`VSEssentials` 55, `VSSurvivalMod` 80, `VSCreativeMod` 4) |

---

## 7. Server Subsystem & Vanilla `ModSystem` Architecture

### Core `ServerSystem` Dependency Graph and Tier Mapping

`ServerMain.Launch()` instantiates 33 core `ServerSystem`s in fixed order. StoryTest enables all 32 safe core systems by default—excluding only `ServerSystemUpnp`, which performs Universal Plug and Play (UPnP) router port forwarding.

Tier 2 (`EmptyWorld`) excludes survival terrain worldgen, vanilla-block-dependent systems, and `VSCreativeMod`. Its extra startup time over Tier 1 (`AssetsOnly`, see Section 6) comes mainly from the 19 additional core `ServerSystem`s and 7 extra runtime `ModSystem`s (such as `WeatherSystemServer` and `PathfindingAsync`).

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
- **Native — Tier 1 (`AssetsOnly`) + Tiers 2–5 (9 systems — mixed `public` and `internal`)**:
  - **Role in StoryTest**: Zero extra threads when `ServerBlockTicks` is stripped in Tier 1. `ServerSystemCalendar` and `ServerSystemBlockSimulation` initialize `GameWorldCalendar`, run `OnLoadedNative`, and resolve real drops, smelting, nutrition, and transition stacks. `ServerSystemInventory` creates the default player inventories (`character`, `hotbar`, `backpack`, etc.) on join so `ConnectPlayer` and `WearableStats` work cleanly with zero threads.
  - **Systems**: `ServerSystemCalendar`, `ServerSystemCommands`, `ServerSystemInventory`, `ServerSystemBlockSimulation`, `ServerSystemRemapperAssistant`, `ServerSystemBlockIdRemapper`, `ServerSystemItemIdRemapper`, `ServerSystemEntityCodeRemapper`, `ServerSystemMonitor`.
- **Native — Tiers 2–5 (`EmptyWorld`, `SuperflatWorld(false)`, `SuperflatWorld(true)`, `StandardWorld(seed)`, and `new ServerOptions()`) (19 systems — mixed `public` and `internal`)**:
  - **Role in StoryTest**: Provide chat commands, `PhysicsManager` entity physics, chunk compression/unloading, and optional relighting. Two `ServerSystemAsync` entries (`ai-pathfinding`, `CheckLeafDecay`) append at runtime via `AddServerThread`, bringing runtime `Server.Systems.Length` to 34 (33 without relight).
  - **Systems**: `ServerSystemClientAwareness`, `ServerSystemNotifyPing`, `ServerSystemKickAfkPlayers`, `PlayerAntiAbuseMonitor`, `ServerySystemPlayerGroups`, `ServerSystemEntitySimulation`, `CmdPlayer`, `ServerSystemAutoSaveGame`, `ServerSystemCompressChunks`, `ServerSystemSupplyChunks`, `ServerSystemSupplyChunkCommands`, `ServerSystemRelight`, `ServerSystemSendChunks`, `ServerSystemUnloadChunks`, `ServerSystemMacros`, `ServerSystemEntitySpawner`, `ServerSystemWorldAmbient`, `ServerUdpNetwork`, `ServerSystemBlockLogger`.

Because 9 native core systems are `internal` in `VintagestoryLib`, the `ServerOptions` factory methods configure `AllowSystems` and `DenySystems` differently by tier:

- `new ServerOptions()`, `ServerOptions.EmptyWorld()`, `ServerOptions.SuperflatWorld(false)`, `ServerOptions.SuperflatWorld(true)`, and `ServerOptions.StandardWorld(seed)` leave `AllowSystems` empty and set `DenySystems = [typeof(ServerSystemUpnp)]`. All 32 safe core systems (including internal ones) start by default, while callers can still exclude public systems (such as `ServerSystemRelight`) via `DenySystems`.
- `ServerOptions.AssetsOnly()` flips to an explicit allowlist with `DenySystems = [typeof(ServerSystem)]` and only Tier 1's 13 core systems in `AllowSystems`. Internal systems like `ServerSystemCalendar`, `ServerSystemCommands`, and `ServerSystemInventory` are resolved by name via reflection.

### Built-In `ModSystem` Dependency Graph (`VSEssentials`, `VSSurvivalMod`, `VSCreativeMod`)

Vintage Story v1.23.0-rc.1 instantiates **139** default server-side `ModSystem`s across its three built-in mods: **55** in `VSEssentials`, **80** in `VSSurvivalMod`, and **4** in `VSCreativeMod`. Startup latency in `SuperflatWorld(true)` is driven by asset volume across vanilla blocks and items (during a cold Tier 4 launch, `ModRegistryObjectTypeLoader` and `RecipeLoader` dominate, while the remaining `ModSystem`s combined take ~40 ms on filtered assets).

Four `ModSystem` dependency groups determine what each tier includes:

- **Core content, recipes & gameplay (104 systems — Tiers 1–5)**:
  - **Assemblies & key systems**: `VSEssentials` (33): `Core`, `ModRegistryObjectTypeLoader`, `ModJsonPatchLoader`, `RoomRegistry`, `POIRegistry`, `PathfindSystem`, `EntityPartitioning`, `ClothManager`, `ModSystemItemRendererOptimizer`, etc. `VSSurvivalMod` (71): `SurvivalCoreSystem`, `RecipeRegistrySystem`, `RecipeLoader`, `CharacterSystem`, `MechanicalPowerMod`, `ModSystemBlockReinforcement`, `ModTemperature`, `SystemTemporalStability`, `ModSystemRifts`, etc.
  - **Dependencies**: Safe with zero background threads and zero logged errors on filtered assets.
- **Background-thread, map & weather systems (7 systems — Tiers 2–5, denied in Tier 1 `AssetsOnly`)**:
  - **Assemblies & key systems**: `VSEssentials` (5): `PathfindingAsync` (`ai-pathfinding` thread), `LeafBlockDecay` (`CheckLeafDecay` thread), `WorldMapManager` (`mapLayerGenThread`), `WeatherSystemServer`, `WeatherSystemCommands`. `VSSurvivalMod` (2): `ModSystemOreMap`, `ModSystemEntityOwnership`.
  - **Dependencies**: `ModSystemOreMap` and `ModSystemEntityOwnership` call `WorldMapManager.RegisterMapLayer`; `WeatherSystemCommands` dereferences `WeatherSystemServer`. Denying all 7 keeps Tier 1 strictly zero-thread and zero-error.
- **Standard-terrain survival worldgen & filtered-asset-incompatible systems (24 systems — Tiers 3–5, denied by default in Tiers 1–2)**:
  - **Assemblies & key systems**: `VSEssentials` (17): 14 `ModStdWorldGen` subclasses (`GenTerra`, `GenCaves`, `GenDeposits`, `GenStructures`, `GenHotSprings`, `GenBlockLayers`, `GenVegetationAndPatches`, etc.), `GenMaps`, `GenLightSurvival`, `WgenCommands`. `VSSurvivalMod` (7): 3 `ModStdWorldGen` subclasses (`GenDevastationLayer`, `GenDungeons`, `GenStoryStructures`), `ModSystemDevastationEffects`, `WgenCommandsExt`, `ModSystemSnowShoveling`, `ModSystemFireFromLightning`.
  - **Dependencies**: `ModSystemDevastationEffects` requires `GenDevastationLayer`'s `"devastation"` channel; `WgenCommands`/`WgenCommandsExt` depend on `GenStructures`/`GenMaps`/`GenDeposits`; `ModSystemSnowShoveling` requires `snowblock-meltable.json` and `ModSystemFireFromLightning` requires `fire.json` and `WeatherSystemServer`. Under Tier 2's empty worldgen allowlist, these systems throw missing-asset exceptions while doing nothing on `superflat` worlds. Under Tier 3's minimal 15-block / 22-item / 8-worldgen allowlist (`SuperflatWorld(false)`), all 24 initialize cleanly with zero errors and zero warnings alongside `VSCreativeMod`.
- **Creative mod & superflat terrain (4 systems — Tiers 3–5 via `ServerOptions.LoadCreativeMod = true`)**:
  - **Assemblies & key systems**: `VSCreativeMod` (4): `Core`, `GenBlockLayersFlat`, `GenLightCreative`, `WorldEdit`.
  - **Dependencies**: `GenBlockLayersFlat.loadGamePre()` requires `worldgen/layers.json` plus claystone and soil blocks, so `LoadCreativeMod` defaults to `false` in Tiers 1–2. In Tiers 3 and 4, it generates real superflat layers (`rock-claystone`, `soil-medium-none`, `soil-medium-normal`) with zero errors; Tier 5 switches `WorldType` to `"standard"` to run standard survival worldgen instead.

### Engine Invariants Shaping StoryTest's Design

Several non-obvious Vintage Story invariants dictate specific guards in `TestServer` and its fakes:

- **Single `OnLoadedNative` invocation**: `ServerSystemBlockSimulation` calls `OnLoadedNative` on every block and item during `OnBeginModsAndConfigReady`. Calling it a second time crashes `CollectibleBehaviorArtPigment` (which nulls a temporary material array on first load). `TestServer` therefore runs its manual fallback only when custom `ServerOptions` exclude `ServerSystemBlockSimulation` (and similarly skips manual `GameCalendar` creation when `ServerSystemCalendar` is active).
- **Live player tracking for entity physics**: `PhysicsManager` skips physics ticks for any entity with zero tracking players, even when marked `AlwaysActive`. Simulating gravity or item pickup therefore requires an online `ConnectedClient` with initialized player data, a loopback network connection (`MockNetConnection`), and a spawned player entity. That player entity also needs a `"playerUID"` watched attribute so `EntityPlayer` inventory slots resolve; `TestServer.ConnectPlayer` encapsulates this setup.
- **Empty `"superflat"` worldgen handler**: When Tier 2 (`EmptyWorld()`) excludes standard survival worldgen and `VSCreativeMod`, `ServerEventAPI.TriggerInitWorldGen` logs an error if no handler exists for `"superflat"`. `FakeServerSystemLoadAndSaveGame` pre-creates an empty `"superflat"` handler whenever `createEmptySuperflatHandler` is `true` (`!Options.LoadCreativeMod` — `true` in Tier 2, `false` in Tiers 3–5) so `TriggerInitWorldGen()` does not log a missing-worldgen error in Tier 2 while missing generators still surface as errors in Tiers 3–5.
- **Conditional mod search path**: Passing `BaseDirectory/..` to `ModLoader` when `BaseDirectory` contains no `modinfo.json` (as in StoryTest's own self-tests) logs a spurious missing-`modinfo.json` error. `ModLoaderHelper` omits that search path and logs a notification instead.
- **Built-in mod DLL deduplication in the test output folder**: MSBuild copies `VSEssentials.dll`, `VSSurvivalMod.dll`, and `VSCreativeMod.dll` into the test output folder alongside the mod under test. Because StoryTest registers those built-in mods directly and `ModContainer.LoadAssembly` fails if a code mod's folder contains multiple DLLs with `ModSystem`s or `[assembly: ModInfo]`, `ModLoaderHelper` strips assemblies carrying the built-in mod IDs (`game`, `survival`, `creative`) from the auto-discovered test output folder—and *only* from that folder, so external code mods whose own DLL carries `[assembly: ModInfo]` are preserved and unpacked natively by `ModLoader.LoadMods`.
- **Single-file external mods and trailing path separators**: Vintage Story's `ModLoader` accepts only search directories (`modSearchPaths`), so passing the parent directory of a `.zip` file also loads every sibling mod in that folder. To isolate individual `.zip`/`.dll`/`.cs` files and folder mods specified via StoryTest's `ServerOptions.AdditionalModPaths`, StoryTest's `ModLoaderHelper` constructs Vintage Story `ModContainer` instances directly and passes only plain directories to `modSearchPaths`, trimming trailing directory separators first because `ModContainer.Unpack` slices relative paths by `FolderPath.Length + 1`.
- **Built-in `WorldConfig` metadata and matching `PlayStyle`**: Most mods only declare default settings in `worldconfig.json`, while the built-in mods define playstyles (`VSSurvivalMod` defines `"surviveandbuild"` and `VSCreativeMod` defines `"creativebuilding"`). On new worlds, `SaveGame.SetNewWorldConfig` throws `NullReferenceException` if no loaded mod defines `ServerArgs.PlayStyle`. StoryTest therefore copies each built-in mod's `WorldConfig` onto its `ModContainer`, defaults Tiers 1–2 (which omit `VSCreativeMod`) to `"surviveandbuild"` (switching to `"creativebuilding"` in `SuperflatWorld`), and validates the playstyle first so mismatches fail with a clear error.

---

## 8. Headless Client Overview (`TestClient`)

[TestClient](../src/TestClient.cs) hosts a real `ClientMain` (`ICoreClientAPI`) inside the test process without opening a visible window or requiring a physical GPU or audio device. To reuse Vintage Story's real asset-loading path rather than writing a separate parser, `TestClient` always pairs with an explicit `TestServer`. In Vintage Story itself, block and item JSON files (`blocktypes/*.json`, `itemtypes/*.json`) are loaded exclusively on the server (`EnumAppSide.Server`). That server-side step applies [JSON patches](https://wiki.vintagestory.at/Modding:JSON_Patching) (files that modify other JSON definitions at load time) and expands [`*ByType` variant rules](https://wiki.vintagestory.at/Modding:Variants) (dictionaries that assign properties per variant). The server then sends the resolved catalog to `ClientMain` inside `Packet_ServerAssets`. See [Client-Server Message Flow](client-server-protocol.md) for a high-level overview of the packets exchanged between server and client.

Running real client code inside a unit test requires satisfying four dependencies that a headless test host does not provide out of the box:

1. **Offscreen 3D graphics**: Vintage Story converts block JSON [shapes](https://wiki.vintagestory.at/Modding:CompositeShape) into triangle meshes (*tessellation*), packs hundreds of small [textures](https://wiki.vintagestory.at/Modding:Textures) into large combined sheets (*texture atlases*), and draws graphical user interface (GUI) dialogs with OpenGL. Section 9 explains how StoryTest supplies an offscreen OpenGL backend with no monitor.
2. **A window shell**: Vintage Story's platform layer reads window dimensions, cursor state, and window focus from a native window object. Section 9 explains how StoryTest supplies a lightweight window object without requiring a Linux desktop session.
3. **Muted audio**: Vintage Story plays sound effects through **OpenAL**, a native 3D audio library that logs warnings or fails when no sound hardware exists. Section 10 explains how StoryTest disables sound before OpenAL initializes.
4. **Controlled client lifecycle and static isolation**: Calling `ClientMain.Start()` directly spawns 8 background threads and several desktop-only or incompatible systems, while client singletons hold process-wide and thread-local static state. Section 11 explains how StoryTest stops those threads, filters out incompatible client systems via `ClientOptions.AllowSystems` and `DenySystems`, and resets every static global on disposal.

### Assets-Only vs. Connected Loopback Modes

`TestClient` chooses between two startup modes based on the paired `TestServer` (or `ClientOptions.ConnectPlayer`). Both modes run Vintage Story's real `HandleServerAssets_Initial()` pipeline unmodified to populate `BlockAtlasManager`, `ItemAtlasManager`, `EntityAtlasManager`, and **colormaps** (biome and seasonal tint tables for grass and foliage). Loaded assets are automatically scoped to the blocks, items, and entities resolved by `TestServer` plus any explicit `ClientOptions.AllowedShapeFiles`/`AllowedTextureFiles`:

1. **Assets-only mode (default on Tier 1 `ServerOptions.AssetsOnly()`, ~1 s warm including server)**: Skips player spawning, chunk synchronization, and client-server networking (`ServerPlayer` is `null`). `TestClient` feeds `TestServer`'s in-memory `Packet_ServerIdentification`, `Packet_ServerLevelProgress` (`PercentComplete = 100`), `Packet_WorldMetaData`, and `Packet_ServerAssets` directly into `ClientSystemStartup`'s real packet handlers (running `ScreenManager.CatalogSounds(null)` and `ModRunPhase.Normal` in between), then pumps `ClientMain.ExecuteMainThreadTasks` until real `HandleServerAssets_Initial()` completes all three atlases, block/item tessellation, `OnBlockTexturesLoaded()`, and `OnLoadedNative()`.
2. **Connected loopback mode (default on Tiers 2–5, ~1–4 s warm over Tier 2)**: Exposes a live player and synced world without opening any OS network sockets. Vintage Story expects a primary reliable channel (`MainNetClient`) and a secondary datagram channel (`UdpNetClient`); StoryTest attaches an in-memory `MockNetClient`/`MockNetConnection` pair to the primary channel, stubs `UdpNetClient` with `NoopUdpNetClient`, and sets `FallBackToTcp = true` so position updates travel over the primary in-memory channel instead of being discarded.
   - **Keepalive safety**: `MockNetConnection` answers server pings synchronously while `GeneralPacketHandler`'s ping handler is stubbed, so tests never time out if they step `TestServer` without stepping `TestClient` or pause in a debugger.
   - **Minimal startup wrapping**: Asset and world handlers stay unmodified except for `ServerAssets`, which defers the item and block atlas threads so `WaitForRealAssetLoading` runs Entity + colormaps → Item → Block sequentially (eliminating Vintage Story's unlocked `BlockAtlasManager.textureNamesDict` and `GameLaunchTasks` startup races). `ServerReady` skips background `.ogg` decoding before requesting join, and `LevelFinalize` freezes `InWorldStopwatch` for deterministic ticks.
   - **Character creation and test APIs**: `ClientOptions.SkipCharacterCreation` defaults to `true` so joining skips `GuiDialogCreateCharacter` (which otherwise pauses the game). Once the handshake finishes, tests can step ticks (`StepTicks`, `SyncWithServer`, `StepUntil`), query/open dialogs (`FindDialog<T>`, `TriggerHotKey`, `DialogOpened`/`DialogClosed`), and simulate press-and-release or held right-clicks (`RightClick`).

---

## 9. Headless Graphics and Windowing (`HeadlessGlContext`)

Vintage Story draws 3D worlds and 2D dialogs through **OpenGL**, a cross-platform 3D graphics API. Every OpenGL call operates on an **OpenGL context**—a thread-local state object that holds uploaded textures, active drawing settings, and compiled graphics programs called **shaders**. When OpenGL renders, it writes pixels into a **framebuffer**, which combines a color buffer with a depth buffer (a per-pixel distance map used to hide surfaces behind closer geometry). Every context reserves **framebuffer `0`** as its default render target, normally attached to the visible game window. Programs can also allocate extra offscreen targets called **Framebuffer Objects (FBOs)** for intermediate passes, such as compositing layered clothing textures.

How a process obtains an OpenGL context and a window depends on the operating system (OS). Above that bootstrap layer, Linux, Windows, and macOS all run the exact same unmodified `ClientPlatformWindows` rendering pipeline. That pipeline depends on two capabilities—an OpenGL context with framebuffer `0`, and a `GameWindowNative` window shell. The diagram below shows how Linux satisfies those two dependencies separately while Windows and macOS satisfy both with one hidden window.

![Headless graphics and windowing dependency tree](diagrams/headless-graphics-deps.svg)

On Linux, desktop windows depend on a running **display server**—either **X11** (selected by the `DISPLAY` environment variable) or **Wayland** (selected by `XDG_RUNTIME_DIR` and `WAYLAND_DISPLAY`). Headless continuous integration (CI) runners, SSH sessions, Docker containers, and sandboxes lack a display server, so opening even a hidden GLFW window fails unless wrapped in a virtual X11 display such as `xvfb-run`. Linux's open-source graphics stack, **Mesa**, solves that by running OpenGL offscreen on a physical GPU or on its built-in CPU software renderer, **llvmpipe**, with no display server.

### Linux Offscreen OpenGL via Mesa EGL

On Linux, [HeadlessGlContext](../src/HeadlessGlContext.cs) creates its OpenGL context directly through **EGL** (Embedded-System Graphics Library), the native context-management API shipped with Mesa. StoryTest accesses EGL through Vintage Story's bundled `OpenTK.Graphics.Egl.Egl` wrapper, requiring no custom P/Invokes.

To open a context with no X11 or Wayland server, `HeadlessGlContext` requests Mesa's `EGL_MESA_platform_surfaceless` extension to obtain an `EGLDisplay` (an EGL connection handle). OpenTK's `Egl.GetPlatformDisplay` helper binds to an older extension symbol (`eglGetPlatformDisplayEXT`) that Linux's vendor-neutral graphics dispatcher (`libglvnd`, `libEGL.so.1`) does not export directly. `HeadlessGlContext` works around that mismatch by looking up the standard EGL 1.5 `eglGetPlatformDisplay` function pointer dynamically via `Egl.GetProcAddress`. It then caches the `EGLDisplay` for the process so subsequent test clients open a new context in ~7 ms.

Opening a surfaceless display alone is not enough for Vintage Story. If a context is activated with no backing surface (`Egl.NO_SURFACE`), framebuffer `0` has no color or depth memory attached (`GL_FRAMEBUFFER_UNDEFINED`). Vintage Story's platform class (`ClientPlatformWindows`) hardcodes `LoadFrameBuffer(EnumFrameBuffer.Default)` to bind framebuffer `0` and select its double-buffered back color buffer (`GL.BindFramebuffer(..., 0)` and `GL.DrawBuffer(Back)`).

`ClientMain.RenderTextureIntoTexture` calls that method right after the entity texture atlas manager (`EntityTextureAtlasManager`) finishes compositing clothing onto a player skin. `HeadlessGlContext` therefore allocates an offscreen **pixel buffer (pbuffer)** via `Egl.CreatePbufferSurface`—with an RGBA8 color buffer (8 bits each for red, green, blue, and alpha) and a 24-bit depth buffer—and binds it in `Egl.MakeCurrent`. That creates a complete, offscreen framebuffer `0` on both a physical GPU and `llvmpipe`, allowing Vintage Story's platform layer to run unmodified.

### Supplying a Window Shell Without OSMesa

Even with EGL providing OpenGL and framebuffer `0`, Vintage Story's platform class (`ClientPlatformWindows`) expects a `GameWindowNative` instance (Vintage Story's OpenTK window subclass) so it can read window dimensions, cursor state, and focus. GLFW ships a built-in dummy backend, `Platform.Null`, that needs no display server, so at first glance it might seem simpler to let GLFW create both the dummy window and the OpenGL context. That fails under both of GLFW's Linux context modes:

- **EGL mode (`ContextApi.EglContextApi`)**: Vintage Story's bundled GLFW 3.4.0 (`Lib/libglfw.so.3`) does not recognize `EGL_MESA_platform_surfaceless`. During `glfwCreateWindow`, GLFW's config chooser (`chooseEGLConfig` in `src/egl_context.c`) requires `EGL_WINDOW_BIT` (configs backed by a real OS window), rejecting every surfaceless Mesa config because surfaceless configs expose only `EGL_PBUFFER_BIT`.
- **Native mode (`NativeContextApi`)**: Without EGL, `Platform.Null` falls back to **OSMesa** (Off-Screen Mesa, `libOSMesa.so.8`), a CPU-only renderer removed from upstream Mesa in 25.1 ([Mesa merge request !33836](https://gitlab.freedesktop.org/mesa/mesa/-/merge_requests/33836)). Some Linux distributions still ship it only as a frozen compatibility package (`mesa-compat-libOSMesa`), and OSMesa also rejects OpenTK's default `ContextFlags.ForwardCompatible` flag (which disables deprecated legacy OpenGL features).

`HeadlessGlContext` avoids both failures by opening the `Platform.Null` window with `OpenTK.Windowing.Common.ContextAPI.NoAPI`. That option passes `GLFW_CLIENT_API = GLFW_NO_API`, instructing GLFW to allocate a lightweight window shell with no OpenGL or OpenGL ES (Embedded Systems) context attached. Applications normally use that mode alongside Vulkan (an alternative 3D graphics API) or a custom EGL context.

To construct a usable window shell under `ContextAPI.NoAPI`, `HeadlessGlContext` bypasses `GameWindowNative`'s constructor and forces focus on. Calling `new GameWindowNative(...)` crashes with `NullReferenceException` because its constructor unconditionally calls `Context.SwapBuffers()`, and `ContextAPI.NoAPI` leaves `NativeWindow.Context` `null`. StoryTest instead allocates an uninitialized `GameWindowNative`, runs the base OpenTK `NativeWindow` constructor directly, and sets `NativeWindow._isFocused = true` via reflection—otherwise `Platform.Null` never delivers focus events and `ClientMain` ignores cursor grabs (`MouseGrabbed`) and world clicks.

### Windows and macOS (`Hidden GLFW Window`)

StoryTest cannot reuse Mesa's `EGL_MESA_platform_surfaceless` path on Windows or macOS because neither OS ships Mesa or desktop-OpenGL surfaceless EGL. Instead, both operating systems provide native windowing layers (**WGL** on Windows, **Cocoa** on macOS) that allow GLFW to create an invisible OpenGL 3.3 Core window without a separate display server.

Two Windows edge cases prevent calling OpenTK's `new GameWindowNative(...)` constructor directly in headless sessions:

1. **Zero monitors in headless sessions**: In Windows SSH Session 0 (or headless CI runners with no attached display), `GLFW.GetPrimaryMonitor()` returns `null`. OpenTK 4's `NativeWindow` constructor unconditionally passes that handle to `GLFW.GetVideoMode`, crashing with an access violation (`0xC0000005`). `HeadlessGlContext.InitHiddenWindow` avoids the crash by calling OpenTK's `GLFW.CreateWindow` directly, attaching `GLFWGraphicsContext` and `GLFWBindingsContext`, and populating the five `GameWindowNative` shell fields Vintage Story reads (including `_isFocused = true`). That single path works identically whether physical monitors are attached or not.
2. **OS screen-size clamping**: By default, Win32's `WM_GETMINMAXINFO` clamps hidden windows to the display resolution (for example, `1024×768` in Windows Session 0), which silently clips dialogs rendered into framebuffer `0` whenever `WindowWidth` or `WindowHeight` exceeds the display (such as `1280×720` or the `1600×960` world map). GLFW's `WM_GETMINMAXINFO` handler overrides `ptMaxTrackSize` whenever explicit limits are set, so `InitHiddenWindow` creates a borderless (`Decorated = false`) hidden window and calls `GLFW.SetWindowSizeLimits(windowPtr, width, height, width, height)` followed by `GLFW.SetWindowSize(windowPtr, width, height)`, verifying via `GLFW.GetWindowSize` that the OS honored the exact dimensions. Both `NativeWindow.ClientSize` (used by `SetupDefaultFrameBuffers()`) and OpenGL framebuffer `0` then match the requested `(WindowWidth, WindowHeight)` unclipped, so Windows runs the exact same direct framebuffer `0` rendering path as Linux.

`InitHiddenWindow` also sets `WindowHintBool.ScaleFramebuffer = false` (keeping framebuffer `0` 1:1 with `ClientSize` on HiDPI displays) and, on macOS, `WindowHintBool.OpenGLForwardCompat = true` (required for OpenGL 3.3+ core profiles). Automated test runs have verified both Linux (physical GPU and CPU `llvmpipe`) and Windows 11 (including headless SSH Session 0); macOS has not yet been exercised on CI.

---

## 10. Reusing Real Client Rendering (`ClientPlatformWindows`)

Once `HeadlessGlContext` supplies framebuffer `0` and a window shell, all operating systems run the exact same unmodified rendering pipeline through `ClientPlatformWindows`. Rather than reimplementing shaders, matrix math, or triangle rasterization in C#, StoryTest drives Vintage Story's own renderer directly. (Despite its name, Vintage Story uses `ClientPlatformWindows` on Windows, Linux, and macOS alike.)

### Adapting `ClientPlatformWindows` for Headless Tests

First, `TestClient` decouples `ClientPlatformWindows` from desktop display servers while preserving its real asset and framebuffer setup:
- **Skip OS display lookup**: Passing `logger: null` to `ClientPlatformWindows`'s constructor bypasses `XPlatformInterfaces.GetInterface()`, which fails without X11 or Wayland on Linux; `ClientPlatformWindowsExtensions.ConfigureForHeadless` then injects StoryTest's `Logger`, virtual window and framebuffer dimensions (`WindowSize`, `FramebufferSize`, `ScreenSize`), and `HeadlessGlContext.Window`.
- **Direct framebuffer `0` rendering**: Disabling offscreen post-processing buffers (`ToggleOffscreenBuffer(false)`) routes `EnumFrameBuffer.Primary` straight into framebuffer `0`.
- **Real asset and framebuffer initialization**: `LoadAssets()` reads base assets from `$(VINTAGE_STORY)/assets`, and `FakeClientPlatform.Start()` invokes real `SetupDefaultFrameBuffers()` after default `ClientSettings` initialize (so `IsNewSettingsFile` is `false` and wide windows `> 1920` px are not clamped to `SSAA = 0.5`).

Second, `TestClient` replaces wall-clock timing and configures atlas sizing before Vintage Story allocates rendering resources. Matching `TestServer`'s frozen `totalUnpausedTime`, `ConfigureForHeadless` resets `uptimeStopWatch` so `EllapsedMs` advances strictly through `StepTicks` without wall-clock drift. `TestClient` also copies `ClientOptions.MaxTextureAtlasSize` into `ClientSettings.MaxTextureAtlasWidth` and `MaxTextureAtlasHeight` before atlas managers initialize.

Third, `TestClient` disables OpenAL audio without breaking client systems that expect non-null sound handles. Setting `ClientSettings.SoundLevel = 0` makes `ClientMain.PlaySoundAt` return before touching OpenAL, but systems such as `ModSystemRifts` call `IClientWorldAccessor.LoadSound` directly and crash if it returns `null`. Because `ClientPlatformWindows` is `sealed`, StoryTest wraps it in [ForwardClientPlatform](../src/ForwardClientPlatform.cs) (mirroring `ForwardServerSystem`) and subclasses it in [FakeClientPlatform](../src/FakeClientPlatform.cs) to replace audio creation with `NoopLoadedSound` and guard `AddOnCrash`/`ClearOnCrash`/`GetAvailableCodecs` when `crashreporter` or `XPlatInterface` is `null`. Pairing that wrapper with `SystemSoundEngine.OnBlockTexturesLoaded()` (which loads `sounds/soundconfig.json` natively) and lazily indexed sound metadata (`ScreenManager.soundAudioData`, `loadAsset: false`) satisfies every audio caller without initializing OpenAL or decoding `.ogg` files.

### Shader Compilation and Offscreen Dialog Capture

`ClientOptions.ResolveAllowLists()` leaves `AssetCategory.shaders`, `AssetCategory.shaderincludes`, and `AssetCategory.sounds` unfiltered so survival-mod shaders compile and sound paths catalog lazily. `TestClient` then compiles Vintage Story's full OpenGL Shading Language (GLSL) shader suite through `ShaderRegistry.ReloadShaders()`, covering `ShaderPrograms.Gui`, `ShaderPrograms.Guigear` (for the temporal gear HUD), `ShaderPrograms.Texture2texture`, and mod shader includes. Above those shaders, Vintage Story's rendering classes run unmodified:

- **`RenderAPIGame`**: Implements `IRenderAPI` for 2D/3D drawing and shader state.
- **`ShapeTesselatorManager`**: Converts block and item shapes into meshes (`TesselateBlocksForInventory`, `TesselateItems`).
- **`InventoryItemRenderer`**: Draws 3D item and block icons inside inventory slots.
- **`EntityTextureAtlasManager`**: Uses real OpenGL FBOs to composite `renderOntoSkin` clothing overlays onto a player skin.
- **`EntityPlayerShapeRenderer` and `EntityShapeRenderer`**: Render 3D character and creature models.

When a test calls `TestClient.RenderDialog` or `RenderDialogs`, Vintage Story draws each `GuiDialog` directly into OpenGL framebuffer `0` (`EnumFrameBuffer.Default`, `ReadBufferMode.Back`) on every OS. `TestClient` offsets Z forward (`+500.0`, advancing by `dialog.ZSize`) so negative-Z elements such as `HudHotbar`'s temporal gear stay inside `OrthoMode`'s clip volume. `GL.ReadPixels` reads the transparent virtual window into memory, scans for the tight bounding box of non-transparent (`alpha > 0`) pixels—avoiding phantom `ElementBounds` margins from `EndClip()`'s `ElementEmptyBounds`, closed titlebar menus, invisible hover text, or oversized tab containers—takes a zero-copy subset view (`SKBitmap.ExtractSubset`) of that rectangle, marks the shared buffer immutable (`SetImmutable()`) so `SKImage.FromBitmap` wraps it without copying, and wraps it in a disposable [RenderedDialog](../src/RenderedDialog.cs) that encodes PNG bytes lazily inside `SavePng`.

---

## 11. Client Startup, Teardown, and Static Globals

### Calling Real `GuiScreenRunningGame.Start()` / `ClientMain.Start()` and Reusing `DestroyGameSession()`

To avoid hand-wiring Vintage Story's 38 `ClientSystem`s, 25 default dialogs/HUDs, `GuiManager`, tessellator, and `GeneralPacketHandler`, `TestClient` drives the engine's real `GuiScreenRunningGame.Start(singleplayer: false, ...)` (mirroring `TestServer`'s reuse of `ServerMain.Launch()`). Before calling it, `TestClient` creates a `ScreenManager` (supplying `Platform`, `hotkeyManager`, and `FrameProfiler`), wraps it in a minimal `GuiScreenRunningGame` subclass, and registers default hotkeys. Passing `singleplayer: false` avoids starting a singleplayer server, and `Connect()` only allocates unconnected managed transport buffers—no OS sockets ever open.

Adapting `ClientMain` *after* `Start()` is safe because `ClientMain.Start()` only constructs the 38 `ClientSystem`s without running their lifecycle phases. `TestClient` then performs three headless adjustments:
- **Stop idle threads and swap transport**: Cancels and joins the 8 idle `ClientThread` workers, replaces the unconnected transport with `MockNetClient`/`NoopUdpNetClient`, and freezes `uptimeStopWatch` and `Client.rand`.
- **Replace mod loading and filter systems**: Substitutes `FakeClientSystemModHandler` for `SystemModHandler` and filters `Client.clientSystems` via `ClientOptions.AllowSystems` and `DenySystems`. By default, 7 incompatible systems are excluded (`SystemMusicEngine`, `SystemPlayerControl`, `SystemRenderNightSky`, `SystemRenderTerrain`, `SystemRenderDecals`, `SystemVideoRecorder`, and `SystemCompressChunks`), disposing them and removing their tick listeners and renderers.
- **Two special audio cases**: `SystemSoundEngine` stays active so `OnBlockTexturesLoaded()` loads `sounds/soundconfig.json`, but its tick listeners (active-sound updates, reverb scanning, and OpenAL device polling) and its `EnumRenderStage.Before` renderer (which updates the 3D audio listener position each frame) are removed. When `ClientOptions.DenySystems` excludes `SystemMusicEngine` (the default, unless overridden via `ClientOptions.AllowSystems`), `MusicEngineCts` is cancelled and `AssetCategory.music` maps to `[]`, while `Client.MusicEngine` stays non-null until disposal so `StartSlowLoadingMusicAndSounds()` exits immediately instead of throwing.

For teardown, `TestClient.Dispose()` delegates game-session cleanup to Vintage Story's real `ClientMain.DestroyGameSession()` (which fires `LeaveWorld`/`LeftWorld`, disposes systems/textures/atlases/world map/external assets, and lets mod background threads exit), while handling the four host-level concerns `DestroyGameSession()` assumes the OS process exit will cover:
1. **Context and player disconnect**: Makes `HeadlessGlContext` current, disconnects `ServerPlayer` if the server is still running, and disposes temporary dialogs opened outside `LoadedGuis`.
2. **Shared server thread-local state**: Preserves `[ThreadStatic]` `PhysicsBehaviorBase.collisionTester` so disposing a client does not break a still-running `TestServer` on the same thread.
3. **Background startup threads**: Joins any unwinding `ClientSystemStartup` atlas-collection or `SystemMusicEngine` threads.
4. **Process-level GPU and static cleanup**: Frees `ShaderRegistry`, the shared index buffer, framebuffers, `PixelPackBuffer`, `screenQuad`, and `HeadlessGlContext`, then resets every client-only global listed below.

### Static and `[ThreadStatic]` Client Globals Lifecycle

Because `ClientMain` and Vintage Story's client helpers store state in process-wide and thread-local statics, `TestClient` enforces at most one live instance per process (throwing `InvalidOperationException` on overlapping construction so out-of-order disposal can never corrupt a live client; see [Running Multiple TestClient Instances](user-guide.md#running-multiple-testclient-instances)). Sequential tests and repeated `TestClient` instances against one `TestServer` stay isolated because `TestClient` reinitializes each client-only global on startup and resets or clears it in `Dispose()`:

| Global | Who Reads It | Handling in `TestClient` |
| --- | --- | --- |
| `ScreenManager.Platform` | `RenderAPIGame`, `UnloadableShape.Load`, `ShapeTesselator`, `ClientWorldMap`, `ShapeTesselatorManager`, `VAO` finalizer | Set via `new ScreenManager(platform)` before `new ClientMain(...)`; replaced in `Dispose()` with a lightweight `IsShuttingDown = true` sentinel (via `ClientPlatformWindowsExtensions.CreateShuttingDownSentinel()`) so `VAO`'s finalizer never dereferences a `null` platform during later GC while holding zero window, OpenGL, or asset references. |
| `ScreenManager.hotkeyManager` | `PlayerCamera` (`SetHotKeyHandler`), GUI dialogs, `TestClient.TriggerHotKey` | Initialized via `new ScreenManager(platform)` and `RegisterDefaultHotKeys()` per `TestClient`; nulled in `Dispose()`. |
| `ScreenManager.soundAudioData` | `ClientMain.LoadSound`, `ModSystemRifts`, `WeatherSimulationSound`, `HudHotbar` | Populated via `ScreenManager.CatalogSounds(null)` (which clears the dictionary first) for `NoopLoadedSound`; cleared in `Dispose()`. |
| `ScreenManager.FrameProfiler` | `ClientMain.ExecuteMainThreadTasks` | Initialized via `new ScreenManager(platform)`; nulled in `Dispose()`. |
| `PhysicsBehaviorBase.collisionTester` (`[ThreadStatic]`) | Server and client entity physics behaviors | Saved before `ClientMain.DestroyGameSession()` (which sets it to `null`) and restored in `Dispose()` so a still-running `TestServer` on the same thread keeps its collision tester. |
| `RuntimeEnv.MainThreadId` | `TextureAtlasManager.GetOrInsertTexture`, `RuntimeCreateNewAtlas`, `ServerMain.AttemptShutdown` | Set to `Environment.CurrentManagedThreadId` so runtime [composite texture](https://wiki.vintagestory.at/Modding:CompositeTexture) generation (including `ColorBurn` overlays) executes **synchronously** on the test thread instead of throwing `RetryTesselationException`; reset to `0` in `Dispose()`. |
| `RuntimeEnv.DPIHScale`, `DPIVScale`, `GUIScale`, `RetroMode`, & `ClientSettings` | `ClientMain`, `GuiComposer`, `GuiElementMap`, `ClientWorldMap`, `InventoryItemRenderer`, `WorldMapManager`, `GuiDialogSurvivalHandbook` | `static ClientSettings()` runs once per process on first access against `TestServerScope`'s empty scratch `GamePaths.DataPath` (never reading the host user's `clientsettings.json` unless user code touched `ClientSettings` before creating `TestServer`). Each `TestClient` clears `ClientSettings.Inst`'s dictionaries/watchers, re-runs `LoadDefaultValues()` without reflection (leaving `IsNewSettingsFile == false`), and initializes `RuntimeEnv.DPIHScale = 1f` and `DPIVScale = 1f` (otherwise `0f` causes divide-by-zero in `GuiElementMap`); `SimulateSessionManagerDoLogin()` populates `PlayerUID` and `PlayerName`; `Dispose()` calls `ClearWatchers()` and resets `DPIHScale = 1f`, `DPIVScale = 1f`, `GUIScale = 1f`, and `RetroMode = false` without writing to disk. |
| `ClientMain.ClassRegistry` | `FakeClientSystemModHandler`, `ClientSystemEntities`, `BlockTypeNet` | Initialized natively by `GameMain`'s constructor during `new ClientMain(...)` and nulled natively by `ClientMain.Dispose()`. |
| `ClientSystemStartup.instance` | `DummyNetConnection.SendServerPacketDirectly` | In singleplayer, `DummyNetConnection` shortcuts server asset packets directly into this static field. `TestClient` waits for `TestServer.WaitForServerAssetsPacket()` before `new ClientMain(...)` and immediately sets `ClientSystemStartup.instance = null` so another server's asset builder cannot hijack an unrelated client. |
| `VtmlUtil.TagConverters` | Rich-text GUI elements using Vintage Text Markup Language (VTML) | Cleared natively by `ClientMain.Dispose()`. |
| `ShapeTesselatorManager.TLTesselator` (`[ThreadStatic]`) | `ICoreClientAPI.Tesselator` | Reloaded via `ReloadTesselator()` after loading shapes and cleared to `null` via `Client?.TesselatorManager?.ThreadDispose()` in `Dispose()` so consecutive `TestClient` tests on the same worker thread never touch a disposed `ClientMain`. |
| `CompositeTexture.basicTexturesCache` & `wildcardsCache` (`[ThreadStatic]`) | `CompositeTexture.Bake` (resolving composite texture layers) | Cleared after asset decoding and in `Dispose()` so cached texture lookups never leak across tests with different allowlists. |
