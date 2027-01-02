# StoryTest — Fast In-Process Unit Testing for Vintage Story Mods

StoryTest runs Vintage Story mod tests inside standard .NET unit-test runners without launching a separate game process or writing save files to disk. Rather than booting the entire game engine, it starts a minimal in-process Vintage Story server with only the vanilla assets each test asks for. That keeps isolated server startup to a fraction of a second instead of ten or more seconds. For client-side and multiplayer mod code, an optional headless test client connects to that server in memory with no game window or monitor required. Tests can verify synced chunks, entities, and inventories, simulate player right-clicks, inspect tessellated block meshes and textures, and render in-game dialogs to PNG images.

## Documentation by Audience

- **Deciding whether to use StoryTest**: Stay on this page for capabilities, trade-offs, measured benchmarks, and comparisons against Atlas and VinTest.
- **Writing tests with StoryTest**: Read the [User Guide](docs/user-guide.md) for project setup, asset allowlists, subset tiers, chunk helpers, and examples.
- **Understanding Vintage Story's client-server model**: Read [Client-Server Message Flow](docs/client-server-protocol.md) for how startup assets, world sync, block edits, and packets that open in-game dialogs move between server and client.
- **Maintaining or extending StoryTest**: Read [Internal Architecture & Fake Subsystems](docs/architecture.md).

---

## What StoryTest Offers

- **Real Vintage Story server code (selective subset)**: Boots Vintage Story's real server classes rather than mocks. By default, it enables 32 of 33 safe core server subsystems, replacing 4 with test-friendly fakes and excluding only network port-forwarding. Five tier presets span from fast asset-only tests (`AssetsOnly()`) and empty worlds (`EmptyWorld()`) to superflat (`SuperflatWorld(false)`, `SuperflatWorld(true)`) and full survival worlds (`StandardWorld(seed)`). All presets run alongside `VSEssentials`, `VSSurvivalMod`, optional `VSCreativeMod`, and the mod under test.
- **Allowlisted vanilla assets — speed vs. explicit setup**: Every asset belonging to the mod under test loads automatically, while vanilla survival assets stay excluded unless listed by filename. Skipping ~15,100 unneeded vanilla blocks and ~5,100 items speeds up startup by 10× or more. Because vanilla assets are excluded by default, each test lists any vanilla blocks, items, or recipes it uses. Keep in mind that vanilla blocks often reference companion items or systems, so loading broad vanilla block sets without their companions can cause unrelated startup errors.
- **In-memory worlds with deterministic chunk loading**: World saves stay strictly in memory rather than modifying real Vintage Story save files on disk, so each test starts clean. Tests can pause background chunk loading and trigger chunk loads or saves synchronously on demand, avoiding flaky `Thread.Sleep` waits.
- **Works with any .NET test framework**: StoryTest is a plain .NET library that drops into MSTest, xUnit, or NUnit inside `dotnet test` and IDE test explorers. It captures logs in memory via `TestLogger` with optional output forwarding to any .NET test runner. Unlike Atlas (which requires xUnit v2 or its standalone CLI) or VinTest (which uses a custom in-game runner outside `dotnet test`), mod authors keep whichever .NET test framework they already use.
- **Skip slow worldgen tests on demand**: Pass `-e STORYTEST_MAX_TIER=2` to `dotnet test` (or set `ServerOptions.MaxTier` in code) to skip slow world-generation tests (Tiers 3–5) during quick local runs. Copying StoryTest's [test.sh](test.sh) helper adds a `--max-tier 2` shorthand. Skipped tests exit before booting Vintage Story and still appear as **Skipped** in MSTest, NUnit, TUnit, and xUnit v3 test reports.
- **Headless client for gameplay, block meshes, and dialogs (`TestClient`)**: Attaches Vintage Story's real client code to a test server with no game window or monitor required. Graphics render offscreen (into memory rather than a monitor) on the host graphics card, or fall back to CPU rendering on graphics-less continuous integration (CI) servers. In asset-only tests, it loads block shapes and combined texture sheets so mods can verify tessellated mesh data (`MeshData`), overlays, and face texture coordinates. In world tests, it connects a player in memory to sync chunks and inventories, right-click blocks/entities/held items, and render opened dialogs to PNG images.
- **No game window, no login, no internet required**: StoryTest never opens a graphical window, checks a Vintage Story account login, or contacts ModDB. Tests therefore run quietly in the background during development and work offline. They also pass on automated CI build servers (such as GitHub Actions) with no graphics card or stored credentials.

### Supported Vintage Story Versions

StoryTest 1.1.x targets .NET 10 (`net10.0`) and is tested on:

- **Linux** with Vintage Story **1.23.0-rc.1**
- **Windows** with Vintage Story **1.23.0-rc.1**

Because StoryTest interacts with internal Vintage Story engine classes (not only public `VintagestoryAPI` interfaces), other minor or major Vintage Story releases are not guaranteed to work without updates. Other 1.23.x releases should work as long as Vintage Story's internal types stay compatible. For Vintage Story 1.22.x, use StoryTest `v1.0.0`. macOS has not been tested.

### Mods Using StoryTest

- [Gourmand](https://mods.vintagestory.at/show/mod/14390) — tests food items, cooking recipes, collectible behaviors, and mod systems.
- [Haven](https://mods.vintagestory.at/haven) — tests terrain surveys, schematic placement, chunk loading, and block access.
- [Lambda](https://mods.vintagestory.at/lambda) — validates mod JSON assets and tests mod logic.

---

## What a Test Looks Like

A typical StoryTest test creates a `TestServer` with only the vanilla assets it needs, loads a chunk synchronously, and exercises normal Vintage Story APIs. The example below verifies that placing a granite block into a freshly loaded chunk reads back as granite:

```csharp
[TestMethod]
public void PlaceGraniteBlock() {
  // Tell StoryTest which vanilla JSON files to load; all assets from the mod
  // under test load automatically.
  ServerOptions options = new() { AllowedBlockFiles = ["rock.json"] };

  // Start a fresh, in-memory test server and tear it down at the end of the
  // test via 'using'.
  using TestServer server = new(options);

  // Pause background chunk loading so the test controls exactly when chunks
  // load—no Thread.Sleep needed.
  server.SetChunkDBThreadPaused(true);

  // Queue chunk column (0, 0) and process the load synchronously on this thread.
  server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
  server.LoadChunksInline();

  // Use standard Vintage Story world APIs to look up, place, and verify blocks.
  Block granite = server.World.GetBlock(new AssetLocation("game:rock-granite"));
  BlockPos pos = new(1, 1, 1);
  server.World.BlockAccessor.SetBlock(granite.Id, pos);
  Assert.AreEqual(granite, server.World.BlockAccessor.GetBlock(pos));
}
```

---

## Comparing Vintage Story Testing Frameworks

Two other active testing frameworks serve Vintage Story modders: [Atlas](https://mods.vintagestory.at/atlas) ([Pixnop/Atlas](https://github.com/Pixnop/Atlas)) and [VinTest](https://mods.vintagestory.at/vintest) ([Artalus/vintest](https://github.com/Artalus/vintest)). Evaluating them comes down to three separate axes:

- **Boot speed**: How long tests wait for a server or game launch before running assertions, determining how fast the edit-test loop feels.
- **Server completeness**: How much of Vintage Story's server engine (all vanilla blocks, items, recipes, world generation, entities, chat commands, and live ticks) runs unmodified without manual allowlists.
- **Client coverage**: How tests inspect client-side behavior. Approaches range from decoding server-to-client messages, to headless block shape and texture loading without a GPU, to running the full graphical client.

Each framework makes a distinct trade-off across those axes:

- **StoryTest (selective in-process unit test library)**: Starts up to 32 safe real Vintage Story server subsystems inside any .NET test runner with tier presets (`AssetsOnly()`, `EmptyWorld()`, `SuperflatWorld(false)`, `SuperflatWorld(true)`, `StandardWorld(seed)`), allowlisted or full vanilla assets, and in-memory saves. An optional headless `TestClient` adds block mesh tessellation (`MeshData`), combined texture sheets, in-memory world/inventory sync, right-click interactions, and offscreen PNG dialog rendering with no game window.
- **Atlas (full headless server integration harness)**: Boots a complete, unmodified headless Vintage Story server inside `dotnet test` (xUnit v2) or its parallel `atlas` CLI. Every test class loads all vanilla items, blocks, entities, recipes, and server systems into a temporary folder on disk.
- **VinTest (out-of-process full client runner)**: Launches the actual graphical `Vintagestory` executable against an existing singleplayer save with a companion test mod (`GametestModsystemBase`). Tests run step chains interleaved with live game ticks, write `TestResults/results.json`, and exit the game.

### Side-by-Side Comparison

Two isolation concepts explain the timing rows below.
- **Fresh server boot**: Starting a brand-new server from scratch so tests share zero world or mod state.
- **Resetting a shared server**: Keeping one already-booted server alive across several tests and reverting world edits between them instead of rebooting.

The three-way comparison below was measured on the same Linux workstation against Vintage Story v1.22.7 (`--no-build` after initial compile) using an identical minimal test placing `game:rock-granite` and reading it back. StoryTest 1.1.0 on Vintage Story v1.23.0-rc.1 was re-measured on the same workstation with comparable or slightly faster results (1.82 s VSTest / 2.52–2.53 s wall; see [tier timings](docs/architecture.md#measured-cold-vs-warm-startup-timings)).

| Dimension | StoryTest (1.1.0) | Atlas (0.13.1–0.17) | VinTest (0.1.0) |
| --- | --- | --- | --- |
| **Execution model** | Selective in-process `ServerMain` | Full in-process headless `ServerMain` | Full out-of-process Vintage Story GUI client |
| **Test framework** | Any .NET runner (MSTest, xUnit, NUnit) | xUnit v2 (`dotnet test`) or `atlas` CLI | Custom runner + `VinTest.Cake` + VS Code ext |
| **Vanilla assets loaded** | Filename allowlist by default (Tiers 1–3); optional all vanilla (Tiers 4–5) | All vanilla (~14,089 blocks, 4,468 items) | All vanilla + client shapes, textures, shaders |
| **1 minimal test (test body / wall)** | 1.82 s VSTest / 2.52–2.53 s wall (1.23.0-rc.1); 1.63–1.92 s / 2.61–2.91 s (1.22.7) | 51 ms body / 12.90 s wall (12.25 s VSTest) | 6–9 ms body / 23.74 s wall (20.34 s at 0 ms delay; 26.53 s new world) |
| **Fresh server boot** | Filtered tiers: ~0.07–0.67 s warm (~0.8–2.2 s cold); unfiltered Tiers 4–5: ~5.6–12.3 s warm (~12–21 s cold) — see [tier timings](docs/architecture.md#measured-cold-vs-warm-startup-timings) | ~11.5 s (`FreshWorld` or new class) | ~20–24 s full client + server relaunch |
| **Resetting a shared server** | Rarely needed (~0.07–0.67 s warm fresh boot in filtered tiers) | `RollbackWorld`: ~0.23–0.26 s snapshot restore | Copies backup `.vcdbs.orig` before relaunch |
| **Headless / offline CI** | Yes (no display, no login) | Yes (no display, no login) | No (needs display/OpenGL + cached VS login) |
| **Code coverage** | Yes (Coverlet via `dotnet test --collect`) | Yes (Coverlet via `dotnet test --collect`) | No built-in runner coverage (runs outside `dotnet test`) |
| **Client coverage** | Headless `TestClient` (block mesh tessellation (`MeshData`), combined texture sheets, in-memory world/inventory sync, right-click interactions, and offscreen PNG dialog rendering—no 3D world rendering) | Decoded server-to-client observation tools (`ITestPlayer.Client`); no client process or client mod code | Full real client (3D graphics, GUI, audio, client mods) |
| **Disk writes** | Savegame and config in memory; isolated scratch folder under test output | Temp scratch dir under `/tmp/atlas/` | Full `--dataPath` savegame & logs on disk |

### Features Supported by Atlas and VinTest (Verified in Real Mods)

Inspecting both frameworks alongside real mod test suites highlights capabilities that Atlas and VinTest provide today beyond StoryTest.

**Atlas — verified in [Manifold](https://github.com/Pixnop/Manifold), [VS-Siding](https://github.com/Graphight/VS-Siding), and [ArcanumLib](https://github.com/DreadMob/ArcanumLib):**

- **Full-engine simulation without allowlists**: Tests interact automatically with unmodified vanilla recipes, `RoomRegistry` airtightness and cellars (VS-Siding), fire, block collapse physics, multi-dimension worldgen (Manifold), and all 33 server systems.
- **Deterministic tick loop and performance profiling**: `await World.Ticks(n)`, `World.Until(...)`, `World.EntitySimulationTicks`, and `World.MeasureTicks(count)` drive and profile real server ticks across all three mods.
- **Full networked test players and server-to-client observation tools**: `World.JoinPlayer(...)` runs Vintage Story's real join sequence (`PlayerNowPlaying`, inventories, privileges, `WalkTo` with `Block.OnEntityCollide`, `LookAt`, `Mount`/`Dismount`). Rather than running a game client, `ITestPlayer.Client` intercepts and decodes server-to-client messages into typed assertions—block `Highlights`, `Particles`, mod-channel `Packets<T>`, `Chat`, `EntityArrivals`/`EntityDepartures`, and `ChunkSends` (Manifold's `ClientMirrorScenarios`, ArcanumLib's `TypedNetworkChannelAtlasTests`).
- **World rollback, restarts, and fixtures**: `RollbackWorld = true` resets blocks, entities, players, and mini-dimensions in ~0.25 s (used 220 times in VS-Siding), while `RestartWorld = true` tests real server-restart persistence. `[AtlasWorld(SaveFile = ...)]` and `atlas fixture` load prebuilt `.vcdbs` saves (ArcanumLib), and `[AtlasDataFiles]` seeds mod configs.
- **Boot diagnostics and CI tooling**: `StrictBootDiagnostics` fails tests on unexpected engine startup warnings (VS-Siding). The standalone `atlas` CLI adds multi-process parallelism (`atlas run --parallel`), cross-version binary restaging (`atlas stage`), and differential Visual Studio Test Results (TRX) regression diffs (`atlas diff`).

**VinTest — verified in [vs-petmapmarkers](https://github.com/Artalus/vs-petmapmarkers) and [vs-glowing-projectiles](https://github.com/Artalus/vs-glowing-projectiles):**

- **Real graphical client and integrated singleplayer**: Runs inside the actual Vintage Story game window with real OpenGL rendering, OpenAL audio, client GUI dialogs, client mod systems, and an interactive player.
- **Interactive debugging and log-error gating**: `ManualMode` launches directly into the prepared world with custom debug commands (used in vs-petmapmarkers to seed animals and inspect behavior live). `VinTest.Cake` writes a process ID (PID) file for VS Code debugger attachment and fails runs on unexpected `[Error]` log lines, with regex suppressions for known engine noise.
- **Live entity behavior and world-map integration**: vs-petmapmarkers tests pet taming, item-triggered variant swaps (`magicbone`), and `EntityBehaviorGrow` pup-to-adult transitions against a real save. It also verifies damage/revive flows, `WorldMapManager` waypoints, and chunk-unload entity reload deduplication.
- **Headless limitation**: Because VinTest launches the full Vintage Story client, running inside a headless sandbox fails immediately (`GLFWException: X11: The DISPLAY environment variable is missing`). Launching against a fresh `--dataPath` stops during startup at Vintage Story's account login check (`Cached session key is invalid, require login`).

## Choosing Between StoryTest, Atlas, and VinTest

- **Choose StoryTest** for fast unit tests with sub-second isolated server boots, narrow vanilla asset dependencies, any .NET test framework, and deterministic inline chunk or save checks. Its headless `TestClient` also covers block mesh tessellation (`MeshData`), combined texture sheets, client-server world sync, right-click interactions, and offscreen PNG dialog rendering (no 3D world rendering) inside offline CI sandboxes.
- **Choose Atlas** for full-server integration and regression suites needing unmodified vanilla worldgen, live ticks, chat commands, real multi-player joins, or decoded server-to-client message assertions. It fits suites that also want cross-version CI parity checks and can absorb ~11–12 s per class boot (amortized across scenarios with `RollbackWorld`).
- **Choose VinTest** for local end-to-end smoke tests needing the real Vintage Story GUI client, visual rendering, or interactive `ManualMode` debugging (~20–24 s per launch on an authenticated desktop install).

---

## Next Steps

Start with the [User Guide](docs/user-guide.md) and the two runnable minimal example mods in `examples/`:

- [examples/vsmodtemplate/](examples/vsmodtemplate/) — minimal mod and StoryTest test project matching [anegostudios/vsmodtemplate](https://github.com/anegostudios/vsmodtemplate)'s mod project layout (omitting `CakeBuild/`, which only packages release `.zip` archives).
- [examples/bare-csproj/](examples/bare-csproj/) — minimal mod and StoryTest test project using plain MSBuild `.csproj` files.

For larger real-world setups, inspect the repositories linked from the [Gourmand](https://mods.vintagestory.at/show/mod/14390), [Haven](https://mods.vintagestory.at/haven), and [Lambda](https://mods.vintagestory.at/lambda) ModDB pages, or browse StoryTest's own self-tests in `test/`.
