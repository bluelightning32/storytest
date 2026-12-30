# StoryTest Internal Architecture & Fake Subsystems

This document is for StoryTest maintainers fixing bugs or adding new Vintage Story subsystem support. For mod-developer usage instructions, see [user-guide.md](user-guide.md).

---

## 1. Architectural Overview

StoryTest runs real Vintage Story server code inside a standard .NET test runner without modifying or recompiling Vintage Story's assemblies. Rather than mocking `ICoreServerAPI` or `IWorldAccessor` from scratch, StoryTest boots a genuine `ServerMain` instance. It replaces only the narrow subsystems incompatible with unit tests and omits unneeded systems and assets for speed.

Four architectural layers cooperate to make an ordinary .NET test host behave like a controlled Vintage Story server:

1. **Runtime environment adaptation**: Vintage Story expects to execute from its installation directory alongside `Lib/`, `Mods/`, and `assets/`. A test runner executes from a test project's build folder instead. This layer redirects assembly loading, native libraries, base asset paths, and runtime data paths so tests run without altering the game installation or user game data.
2. **Server lifecycle control**: A standalone server runs continuously against wall-clock time until stopped externally. Unit tests need fast startup, deterministic tick and chunk stepping, and clean teardown. This layer intercepts server boot before configuration begins, drives ticks, chunk loads, and saves synchronously during tests, and drains background packet building and joins background threads cleanly on disposal.
3. **Subsystem substitution and filtering**: Real Vintage Story subsystems write savegames to disk, contact external servers, and load tens of thousands of vanilla assets. This layer swaps incompatible subsystems for in-memory fakes. It also filters `ServerSystem`s and vanilla assets according to `ServerOptions`.
4. **Engine internals access**: Much of Vintage Story's server orchestration and subsystem wiring is `private` or `internal` inside `VintagestoryLib`. This layer presents a typed surface (`src/extensions/`) over those members. Keeping reflection isolated behind typed wrappers keeps fakes readable and eases upgrades across Vintage Story releases.

---

## 2. Runtime Environment Adaptation

### What Vintage Story Expects

When Vintage Story starts normally, the server executable runs from the installation root alongside `Lib/`, `Mods/`, and `assets/`. Three engine mechanisms depend on that directory layout:

- **Managed assembly probing**: `ServerProgram.Main` registers Vintage Story's `AssemblyResolver`, which probes `Binaries`, `Binaries/Lib`, `BinariesMods`, and `DataPathMods`—all rooted at `AppDomain.CurrentDomain.BaseDirectory`. Inside a .NET test host, `BaseDirectory` points to the test output folder (such as `test/bin/Debug/net10.0/`). That folder lacks `Lib/` and `Mods/` when mods mark Vintage Story references `Private="false"`.
- **Native library resolution**: Managed assemblies shipped with the game (such as `VintagestoryLib` and `cairo-sharp`) call native shared libraries via Platform Invoke (P/Invoke). When MSBuild copies a managed DLL into the test output folder, .NET searches for native binaries beside that copy instead of `$(VINTAGE_STORY)`. In addition, `ZstdNative`'s static constructor registers its own `DllImportResolver` on `VintagestoryLib` against `BaseDirectory`. Because .NET allows only one resolver per assembly, registering a competing resolver first breaks `ZstdNative`.
- **Base assets and runtime data paths**: `GamePaths`'s static constructor derives `GamePaths.AssetsPath` from `BaseDirectory`. Separately, `ServerProgram` directs `GamePaths.DataPath` to a persistent user folder (defaulting to `~/.config/VintagestoryData/`). Subsystems such as `MagicNum`, `PlayerDataManager`, `ServerSystemMacros`, `ModLoader`, `ModConfig`, and loggers read and write files under that path.

### How StoryTest Adapts the Environment

StoryTest satisfies those expectations before `ServerMain` initializes, using two cooperating components:

- **Assembly and native-library hooks ([AddVintageStoryPath.cs](../src/AddVintageStoryPath.cs))**: A `[ModuleInitializer]` runs automatically before any test executes and subscribes to `AssemblyResolve` so missing managed dependencies fall back to `$(VINTAGE_STORY)`, `Lib/`, and `Mods/`. Before server construction, `TestServer` validates that `VINTAGE_STORY` points to a directory containing `VintagestoryAPI.dll` and `assets/`, throwing an actionable `InvalidOperationException` immediately if misconfigured. For each loaded assembly mirrored in `$(VINTAGE_STORY)`, StoryTest attaches an `AssemblyDependencyResolver`-backed native resolver pointing at the installation copy. To avoid colliding with `ZstdNative`, the initializer temporarily points `APP_CONTEXT_BASE_DIRECTORY` at `$(VINTAGE_STORY)`, triggers `ZstdNative` initialization, and immediately clears the override.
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

**Shutdown and disposal**: On exit, `ServerProgram` calls `ServerMain.Stop()` followed by `ServerMain.Dispose()`. `Dispose()` clears static `ServerMain.Logger` without waiting for the background asset-packet builder to finish.

### How StoryTest Controls the Lifecycle

[TestServer](../src/TestServer.cs) mirrors `ServerProgram`'s setup where possible and replaces only the parts that block fast, deterministic tests.

**Launch interception**: Before calling real `Server.Launch()`, `TestServer` assigns `FakeServerSystemHeartbeat` to `ServerMain.HeartbeatSystem`. StoryTest targets `HeartbeatSystem` specifically for two reasons. First, it is the only system `Launch()` checks for `null` before overwriting, making it the sole hook point after `Systems` is populated and before `Configuration` runs. Second, excluding it from `ServerOptions.AllowSystems` prevents the real heartbeat from running master-server HTTP requests.

At `Initialization`, the fake's callback substitutes required fakes and filters `Server.Systems` to the allowlisted subset. By default, that subset has 5 systems: `FakeServerSystemModHandler`, `FakeServerSystemLoadAndSaveGame`, `FakeServerSystemLoadConfig`, `ServerSystemAutoSaveGame`, and `ServerSystemRelight`. The callback removes the `Relight` thread if `ServerSystemRelight` is excluded, and replaces denied entries inside the active `EnterRunPhase` array with no-op stubs (see Section 4). Because `ServerSystemBlockSimulation` and `ServerSystemCalendar` are excluded by default, `TestServer.OnLoadAssetsDone` manually calls `OnLoadedNative` on items and blocks and initializes `GameWorldCalendar`. `FakeServerSystemModHandler` also overrides `OnBeginConfiguration` to skip offline ModDB HTTP safety-list fetches, and omits `BaseDirectory/..` from `ModLoader` search paths (logging a notification instead of a spurious missing-`modinfo.json` error) when `modinfo.json` is absent.

**Deterministic stepping and offline players**: Rather than racing wall-clock timers or background chunk workers, `TestServer` exposes synchronous test helpers:

- **Chunk operations (`SetChunkDBThreadPaused`, `LoadChunksInline`, `SaveGameInline`, `RunMainTasksUntil`)**: Pause `chunkdbthread` and invoke Vintage Story's own chunk-supply, autosave, database-save, and main-thread task steps inline on the test thread.
- **Tick stepping (`StepTicks`)**: Calling `ServerMain.Process()` directly in a test sleeps on wall-clock time (and skips ticks when elapsed wall-clock time is zero). `TestServer` stops `ServerMain.totalUnpausedTime` once launch finishes so `World.ElapsedMilliseconds` does not drift in wall-clock time; `StepTicks` then advances `totalUnpausedTime` by exact simulated milliseconds (for AI cooldowns and timers) alongside server ticks, game-tick events, and main-thread queues.
- **Offline players (`GetOrAddPlayer`)**: Creates and registers a `ServerPlayer` backed by a `ConnectedClient` and fresh `ServerWorldPlayerData`.

**Fast, race-free teardown**: `TestServer.Dispose()` is idempotent and replaces `ServerMain.Stop()`'s 520 ms polling loop with four deterministic steps:

1. Wait for the background asset-packet builder task to finish completely (not merely publish its packet buffer), closing the race where disposal nulls `ServerMain.Logger` mid-log.
2. Mark the server stopped in hard-exit mode (skipping save-on-shutdown), ensure `ServerMain.Logger` is active, and enter `Shutdown`.
3. Cancel this server's per-instance `ServerThreadsCts`, join each live thread (up to 1 second each), invoke `ShutDown()` on this server's `ServerThreadLoops` (avoiding process-global `ServerThread.shouldExit` so concurrent `TestServer` instances keep running), and enter `Exit`.
4. Dispose `ServerMain` and release the active-server scope so shared static state cleans up only when the final server exits.

---

## 4. Subsystem Substitution Patterns

Every fake in StoryTest keeps as much real Vintage Story code running as possible and overrides only the specific methods or hooks that fail in unit tests. StoryTest never uses Harmony patching; instead, because Vintage Story's types vary in visibility and wiring, five substitution patterns cover all fakes:

- **Direct subclassing**: When a target class (`ServerSystemHeartbeat`, `ServerSystemModHandler`, `ServerSystemLoadConfig`) is `public`, the fake inherits from it and overrides only the incompatible hooks. Unaffected lifecycle methods stay inherited.
- **Delegation wrapping**: Vintage Story's base class `ServerSystem` is `public`, but concrete core systems such as `ServerSystemLoadAndSaveGame` are `internal` in `VintagestoryLib`, so StoryTest cannot inherit from them directly. Instead, [ForwardServerSystem](../src/ForwardServerSystem.cs) inherits from the `public` base class `ServerSystem`, holds the real `internal` instance in a field, and forwards every virtual lifecycle and tick method to it. A fake (such as `FakeServerSystemLoadAndSaveGame`) then subclasses `ForwardServerSystem` and overrides only the incompatible hooks. When needed, it calls private helpers on the wrapped instance via reflection and rewires engine references (such as the chunk thread's system list) to itself.
- **Interface implementation**: When Vintage Story already abstracts a dependency behind an interface (`IGameDbConnection`), StoryTest implements that interface in memory. It then assigns the implementation to the existing field without modifying calling code.
- **Interface decoration**: When Vintage Story holds a list of interface instances (such as `IAssetOrigin` in `CustomModOrigins`), StoryTest wraps each instance in a decorator (`FilterOrigin`). The decorator intercepts calls and delegates allowed work to the wrapped origin.
- **Initialization-loop replacement**: `ServerMain.EnterRunPhase(EnumServerRunPhase.Initialization)` copies `Server.Systems` into a local array reference before iterating over it. When that loop reaches `FakeServerSystemHeartbeat` (index 27 of 33), assigning a filtered array to `Server.Systems` stops denied systems from running in later phases. However, the active `foreach` loop keeps iterating over the original array. Five systems sit after `HeartbeatSystem`—including `ServerUdpNetwork` (index 30), whose `OnBeginInitialization()` starts physics threads and crashes when `ServerSystemEntitySimulation` is excluded. Overwriting each denied entry inside that original array with [NoOpServerSystem](../src/NoOpServerSystem.cs) (whose `OnBeginInitialization()` does nothing) lets the active loop finish safely without initializing denied systems.

**Preserving `ServerMain` state during construction**: Some Vintage Story constructors mutate shared `ServerMain` state as a side effect. For example, `ServerSystemModHandler`'s constructor runs `server.api = new ServerCoreAPI(server)`. By the time StoryTest substitutes `FakeServerSystemModHandler` during `Initialization`, other core systems (such as `ServerSystemCommands` and `ServerSystemAutoSaveGame`) have already registered chat commands and cached references on the original `ServerCoreAPI`. Letting the base constructor replace `ServerMain.api` with a blank instance would discard those registrations and split `ServerMain.api` from what earlier systems hold. StoryTest therefore makes the fake's constructor `private` and exposes a static `Install(...)` factory that saves `ServerMain.api` before construction and restores it afterward in straight-line code.

---

## 5. Catalog of Fake Subsystems

Each fake class documents its full specification in XML doc comments so details stay next to the code. Those comments state which real system it replaces, whether it is required or optional, what it does, and which unit tests fail with the real system.

| Fake Class | Real Vintage Story Type Replaced | Required or Optional | Pattern |
| --- | --- | --- | --- |
| [FakeServerSystemHeartbeat](../src/FakeServerSystemHeartbeat.cs) | `ServerSystemHeartbeat` | Required | Direct subclassing |
| [FakeServerSystemModHandler](../src/FakeServerSystemModHandler.cs) | `ServerSystemModHandler` | Required | Direct subclassing |
| [FakeServerSystemLoadConfig](../src/FakeServerSystemLoadConfig.cs) | `ServerSystemLoadConfig` | Required | Direct subclassing |
| [FakeServerSystemLoadAndSaveGame](../src/FakeServerSystemLoadAndSaveGame.cs) | `ServerSystemLoadAndSaveGame` (`internal`) | Required (when saves enabled) | Delegation wrapping |
| [FakeGameDbConnection](../src/FakeGameDbConnection.cs) | `SQLiteDbConnectionv2` (`IGameDbConnection`) | Required (via `FakeServerSystemLoadAndSaveGame`) | Interface implementation |
| [FilterOrigin](../src/FilterOrigin.cs) | `IAssetOrigin` (vanilla `CustomModOrigins`) | Optional in effect (`DisallowByDefault = false` passes all through) | Interface decoration |
| [NoOpServerSystem](../src/NoOpServerSystem.cs) | Disallowed `ServerSystem` slots during init | Required when denying systems | Initialization-loop replacement |

---

## 6. Asset Origins

### How Vintage Story Loads Assets

`AssetManager` layers assets from three distinct origins during `LoadAssets`:

1. **`GameOrigin` (`$(VINTAGE_STORY)/assets/game/`)**: ~525 core assets (`shapes/block/basic/cube.json`, `textures/unknown.png`, `textures/environment/sunlight.png`, base configs, and `entities/humanoid/player.json`).
2. **`CustomModOrigins` (`$(VINTAGE_STORY)/assets/survival/`)**: ~20,000 vanilla content files (~14,091 blocks, ~4,469 items, 820 entities, 1,152 grid recipes, plus shapes, textures, and worldgen configs).
3. **`CustomAppOrigins`**: Unpacked mod directories discovered by `ServerOptions.ResolvePaths()`.

### How StoryTest Filters Vanilla Assets

StoryTest leaves `GameOrigin` and `CustomAppOrigins` unfiltered so core engine files and every asset belonging to the mod under test always load. Vanilla `CustomModOrigins` are wrapped in `FilterOrigin`, which leaves `worldproperties` and `config` open and filters all other categories against `ServerOptions` allowlists when `DisallowByDefault` is `true`.

When a category's allowlist is empty, `FilterOrigin` returns an empty list immediately instead of scanning ~20,000 disallowed survival files. That cuts `AssetManager.AddExternalAssets` from ~273 ms to ~5 ms. Stopping and joining `Serverthreads` on disposal also prevents a ~9-thread-per-server leak across repeated runs (previously process thread counts grew from 42 to 124 and degraded warm startup past 2,000 ms).
