# Using StoryTest in Mod Unit Tests

This guide explains how to add StoryTest to a Vintage Story mod project and write fast, reliable unit tests. For an overview and a comparison against Atlas and VinTest, see [readme.md](../readme.md). For maintainer internals and fake-subsystem details, see [architecture.md](architecture.md).

---

## 1. Purpose & Overview

Testing Vintage Story mod code against hand-written mocks breaks easily whenever the game changes asset formats, variant expansion, or chunk storage. Starting a full Vintage Story server for every unit test is just as impractical. Booting every base-game block, item, recipe, and worldgen asset takes six to twelve seconds and touches real save files on disk.

StoryTest bridges that gap by running real Vintage Story server code inside a standard .NET test runner while loading only the features each test needs. Base-game assets are allowlisted by filename, savegames and server configuration stay in memory, and `GamePaths.DataPath` is isolated from your real game data. After Just-In-Time (JIT) warmup, filtered test servers boot in a fraction of a second (see Section 4 for per-tier speeds). For client-side mod code, StoryTest also provides a headless `TestClient` that runs Vintage Story's real client engine without a game window or monitor. Tests can use it to verify tessellated block meshes (`MeshData`), textures, player interactions, and in-game dialogs.

---

## 2. Getting Started

Before running StoryTest tests, set the `VINTAGE_STORY` environment variable to your local Vintage Story installation directory (the folder containing `VintagestoryAPI.dll` and `assets/`). StoryTest uses `VINTAGE_STORY` to load Vintage Story's libraries and base-game assets.

### Copy an Example Test Project

The `examples/` directory in this repository contains two complete, runnable minimal mods with StoryTest test suites. Pick the example that matches your mod's project structure:

- **Official template layout ([examples/vsmodtemplate/](../examples/vsmodtemplate/))**: Matches [anegostudios/vsmodtemplate](https://github.com/anegostudios/vsmodtemplate)'s mod project layout (`ModTemplate/ModTemplate.csproj`), compiling to `bin/$(Configuration)/Mods/mod` and marking `modinfo.json` and `assets/**` as `<Content CopyToOutputDirectory="PreserveNewest" />`. It omits `CakeBuild/` (and `build.sh` / `build.ps1`) because Cake only handles release `.zip` packaging and is not needed for StoryTest unit tests. Copy [ExampleMod.Tests/](../examples/vsmodtemplate/ExampleMod.Tests/) beside your mod project folder.
- **Bare `.csproj` layout ([examples/bare-csproj/](../examples/bare-csproj/))**: Uses MSBuild directly without Cake (matching repositories like Gourmand, with `src/`, `resources/modinfo.json`, `resources/assets/`, `test/`, and `zip/zip.csproj` for packaging a release `.zip`). Copy [test/](../examples/bare-csproj/test/) beside your `src/` folder.

After copying the matching test project into your mod repository, follow four steps:

1. **Add StoryTest to your repository**: StoryTest is not currently available on NuGet, so include its source directly in your repository—for example, as a git submodule:

   ```bash
   git submodule add https://github.com/bluelightning32/storytest.git storytest
   ```

   You can also clone or copy the StoryTest repository into a sibling folder if you do not use git submodules.

2. **Update the `<ProjectReference>` paths in the copied test `.csproj`**: Replace the placeholder mod and StoryTest paths so they point to your mod's `.csproj` and `storytest/src/storytest.csproj`.

   For `vsmodtemplate` (`ExampleMod.Tests/ExampleMod.Tests.csproj`):

   ```xml
   <ItemGroup>
     <!-- Update these two paths to match your mod project and StoryTest folder. -->
     <ProjectReference Include="../MyMod/MyMod.csproj" />
     <ProjectReference Include="../storytest/src/storytest.csproj" />
   </ItemGroup>
   ```

   For bare `.csproj` (`test/BareMod.Tests.csproj`), also check that the `CopyModInfo` target points to your `modinfo.json`:

   ```xml
   <ItemGroup>
     <!-- Update these two paths to match your mod project and StoryTest folder. -->
     <ProjectReference Include="../src/MyMod.csproj" />
     <ProjectReference Include="../storytest/src/storytest.csproj" />
   </ItemGroup>

   <Target Name="CopyModInfo" AfterTargets="Build"
           Inputs="../resources/modinfo.json"
           Outputs="$(OutputPath)modinfo.json">
     <Copy SourceFiles="../resources/modinfo.json"
           DestinationFiles="$(OutputPath)modinfo.json"
           SkipUnchangedFiles="true" />
   </Target>
   ```

3. **Add the test project to your solution file**: From your solution directory, run the .NET CLI command (which works for both `.slnx` and classic `.sln` files):

   ```bash
   dotnet sln add MyMod.Tests/MyMod.Tests.csproj
   ```

   If you prefer not to use the CLI:

   - For a `.slnx` file, add a `<Project>` entry directly in a text editor:

     ```xml
     <Solution>
       <Project Path="MyMod/MyMod.csproj" />
       <Project Path="MyMod.Tests/MyMod.Tests.csproj" />
     </Solution>
     ```

   - For a classic `.sln` file in Visual Studio, right-click the solution in Solution Explorer and choose **Add > Existing Project** (see Microsoft's [Solution Explorer Add menu guide](https://learn.microsoft.com/en-us/visualstudio/ide/use-solution-explorer#the-add-menu)).

4. **Run `dotnet test`**: Run `dotnet test` from your solution directory to build and execute the copied example tests.

   Expected output for the `vsmodtemplate` example (`examples/vsmodtemplate/`):

   ```text
   Starting test execution, please wait...
   A total of 1 test files matched the specified pattern.

   Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 1 s - ExampleMod.Tests.dll (net10.0)
   ```

   Expected output for the bare `.csproj` example (`examples/bare-csproj/`):

   ```text
   Starting test execution, please wait...
   A total of 1 test files matched the specified pattern.

   Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 1 s - BareMod.Tests.dll (net10.0)
   ```

### How the Minimal Test Project Works

Inspect [ExampleMod.Tests.csproj](../examples/vsmodtemplate/ExampleMod.Tests/ExampleMod.Tests.csproj) or [BareMod.Tests.csproj](../examples/bare-csproj/test/BareMod.Tests.csproj) to see the full project file. Four pieces make either setup work automatically:

- **Mod code discovery (`modinfo.json`)**: Vintage Story's mod loader recognizes a folder as a code mod only when `modinfo.json` sits beside its compiled DLL. Because `vsmodtemplate` marks `modinfo.json` as `<Content CopyToOutputDirectory="PreserveNewest" />`, MSBuild copies it into the test output folder automatically. In a bare `.csproj` layout, the test project copies `resources/modinfo.json` using the `CopyModInfo` target.
- **Automatic discovery of your mod's own assets**: StoryTest searches upward from the test assembly for your mod's `assets/` directory (supporting both `vsmodtemplate` and `resources/assets/` layouts, as verified in [FindsAssetsInGourmandLayout](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerOptionsTest.cs&q=FindsAssetsInGourmandLayout)). Every block, item, recipe, shape, and texture belonging to your mod loads automatically without allowlisting.
- **Selective loading of base-game assets**: Base Vintage Story assets from `VINTAGE_STORY` stay excluded by default so startup remains fast. Tests opt in only to the vanilla JSON files they need.
- **Runtime Vintage Story resolution**: StoryTest registers an assembly and native-library resolver pointing at `VINTAGE_STORY`. Regular `dotnet test` runs therefore need no extra copy settings, even when your mod marks Vintage Story DLLs `<Private>false</Private>`.

---

## 3. A First Unit Test

The example test class below (from [ExampleModTests.cs](../examples/vsmodtemplate/ExampleMod.Tests/ExampleModTests.cs)) exercises Tiers 0, 1, and 2. It validates mod JSON syntax without starting Vintage Story, verifies your `ModSystem` and custom item load, and places a vanilla block in an in-memory world:

```csharp
using Delightful.StoryTest;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ExampleMod.Tests;

// [TestClass] and [TestMethod] are MSTest attributes that mark test classes
// and methods for the test runner. StoryTest works with any .NET test
// framework, so you can replace these with xUnit ([Fact]) or NUnit
// ([TestFixture] / [Test]) equivalents.
[TestClass]
public class ExampleModTests {
  [TestMethod]
  public void ModJsonFilesAreValid() {
    // Tier 0 validates every *.json file in your mod's assets/ folder (plus
    // modinfo.json) without starting Vintage Story. It checks for valid JSON
    // syntax and rejects unexpected trailing text, while allowing Vintage
    // Story's // and /* */ comments. Block and item semantics are checked when
    // Vintage Story loads in Tier 1+.
    int validated = new ServerOptions().ValidateJsonFiles();
    Assert.IsGreaterThan(0, validated);
  }

  [TestMethod]
  public void LoadsModSystemAndCustomItem() {
    // Tier 1 (AssetsOnly) loads mod code and assets without chunks or
    // background server threads.
    ServerOptions options = ServerOptions.AssetsOnly();
    using TestServer server = new(options);

    // Retrieve the mod's ModSystem through the standard ICoreServerAPI.
    ExampleModSystem modSystem =
        server.Api.ModLoader.GetModSystem<ExampleModSystem>();
    Assert.IsNotNull(modSystem);
    Assert.IsTrue(modSystem.StartedOnServer);

    // Mod assets load automatically without being listed in ServerOptions.
    Item coin = server.World.GetItem(new AssetLocation("examplemod:luckycoin"));
    Assert.IsNotNull(coin);
    Assert.AreEqual(64, coin.MaxStackSize);
  }

  [TestMethod]
  public void PlacesVanillaBlockInInMemoryWorld() {
    // Tier 2 (EmptyWorld) enables chunks and world APIs; allowlist only the
    // vanilla JSON file needed by this test.
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);

    // StoryTest helper: pause Vintage Story's background chunk loader so chunk
    // I/O runs deterministically on this test thread.
    server.SetChunkDBThreadPaused(true);
    // Vintage Story API: queue chunk column (0, 0) for loading because block
    // (1, 1, 1) sits inside it (chunks are 32x32 blocks horizontally, and
    // blocks cannot be placed in unloaded chunks).
    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    // StoryTest helper: run the queued chunk load immediately on this thread.
    server.LoadChunksInline();

    ExampleModSystem modSystem =
        server.Api.ModLoader.GetModSystem<ExampleModSystem>();
    BlockPos pos = new(1, 1, 1);
    Block placed = modSystem.PlaceGranite(server.World, pos);

    Assert.AreEqual(new AssetLocation("game:rock-granite"), placed.Code);
  }
}
```

---

## 4. Choosing the Right Vintage Story Subset

Starting Vintage Story features a test never uses slows down the test suite without adding coverage. Pick the smallest tier that supports what your test checks:

| Tier | How to Start | Warm Speed (Cold First Run) | What Is Available | Best For |
| --- | --- | --- | --- | --- |
| **0 — JSON & asset paths only** | `new ServerOptions().ValidateJsonFiles()` or `ResolvePaths()` | < 5 ms | Auto-discovered paths to your mod's `assets/` folders plus built-in JSON syntax validation (without starting Vintage Story) | [Validating mod JSON syntax](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerOptionsTest.cs&q=ValidateJsonFilesAcceptsValidJsonAndRejectsSyntaxErrors) (like `ModJsonFilesAreValid` above) and [discovering mod asset folders](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerOptionsTest.cs&q=FindsAssetsInGourmandLayout). |
| **1 — Assets & mod systems** | `ServerOptions.AssetsOnly()` | ~0.07 s (~0.8 s cold) | Mod code (`ModSystem`s), all mod assets, allowlisted base-game assets, resolved drops and recipes, calendar, player inventories (`ConnectPlayer`), zero background threads | Verifying `ModSystem` startup and custom items (like `LoadsModSystemAndCustomItem` above), [block drops and properties](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerTiersTest.cs&q=AssetsOnlyTierBootsCleanlyWithZeroThreadsAndZeroErrors), [filtered vanilla items](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/LoadAssets.cs&q=VSItemsFiltered), and [cooking recipes and character classes](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/VanillaModSystemsTest.cs&q=CharacterSystemAndColorMapsAndCookingRecipesLoad). |
| **2 — Empty in-memory world** | `ServerOptions.EmptyWorld()` | ~0.15 s (~1.0 s cold) | Tier 1 plus an in-memory world, chunk loading/saving, chat commands, entities, physics, inventories, and runtime world systems | [Block placement](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/BlockAccess.cs&q=GetSetBlockAt), [chunk save/reload persistence](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/BlockAccess.cs&q=ReloadChunk), [chat commands](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerSystemsTest.cs&q=ServerSystemCommandsExecutesTimeAndSetBlock), [entity physics and inventories](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerSystemsTest.cs&q=ServerSystemEntitySimulationAndPhysicsMoveSpawnedItemEntity), [creature AI hunting and combat](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/VanillaModSystemsTest.cs&q=WolfCatchesAndKillsHareInFencedPen), [enclosed room checks](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/VanillaModSystemsTest.cs&q=RoomRegistryDetectsEnclosedRoomAndOpening), [pathfinding](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/VanillaModSystemsTest.cs&q=PathfindSystemAndPathfindingAsyncFindPathOverFloor), and [block reinforcement](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/VanillaModSystemsTest.cs&q=BlockReinforcementAddsAndConsumesStrength). |
| **3 — Filtered superflat world** | `ServerOptions.SuperflatWorld(false)` | ~0.7 s (~2.2 s cold) | Tier 2 plus all 139 built-in `ModSystem`s (including `VSCreativeMod` and worldgen systems) with minimal allowlisted block, item, and worldgen files generating real creative superflat ground | [Superflat terrain tests](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerTiersTest.cs&q=SuperflatWorldFilteredTierGeneratesTerrainWithAllSubsystems) needing claystone, soil, and grass layers or all built-in subsystems without loading all vanilla assets. |
| **4 — Unfiltered superflat world** | `ServerOptions.SuperflatWorld(true)` | ~5.6 s (~12 s cold) | Everything in Tier 3 plus all base-game blocks, items, entities, recipes, creative superflat terrain, and asset-manager `Lang.Load` localization | [Full-vanilla superflat tests](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerTiersTest.cs&q=SuperflatWorldUnfilteredTierBootsWithZeroErrorsAndSuperflat) needing unmodified crafting graphs, mod/patched localization files, or creative superflat grass layers without allowlists. |
| **5 — Standard survival world** | `ServerOptions.StandardWorld(seed)` | ~12 s (~21 s cold) | Everything in Tier 4 plus `"standard"` survival terrain world generation seeded deterministically with `seed` | [Standard survival terrain tests](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerTiersTest.cs&q=StandardWorldTierGeneratesSeededTerrainAtOrAboveSeaLevel) needing seeded natural terrain. |
| **Headless client** | `new TestClient(server, options)` | ~1 s (Tier 1) / ~1–4 s over Tier 2 | Real client engine (`ICoreClientAPI`), block mesh tessellation (`Api.Tesselator`), and combined texture sheets (`Api.BlockTextureAtlas`) on Tier 1+, plus in-memory client-server sync, `RightClick` interactions, open/close dialog events (`DialogOpened`/`DialogClosed`), and PNG dialog rendering with no game window on Tier 2+ | [Block shape meshing and layered texture tests](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=TesselatesBlockShapesAndInsertsColorBurnTexture) and [client/server right-click and chest dialog rendering tests](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=RightClickingChestOpensAndRendersInventoryDialog). |

### Skipping Expensive Tiers (`--max-tier` / `STORYTEST_MAX_TIER`)

Every `ServerOptions` preset sets `ServerOptions.Tier` (1 for `AssetsOnly()`, 2 for `EmptyWorld()` / `new ServerOptions()`, 3 for `SuperflatWorld(false)`, 4 for `SuperflatWorld(true)`, and 5 for `StandardWorld(seed)`). During fast local edits you can skip higher-tier tests before Vintage Story boots so they still appear as **Skipped** in test reports:

```bash
# Directly via dotnet test
dotnet test --no-build -c Debug -e STORYTEST_MAX_TIER=2
```

If you want a `--max-tier` shortcut (plus automatic read-only `$HOME` sandbox support), copy StoryTest's [test.sh](../test.sh) into the root of a repository that contains a single `.slnx` file—for example, `cp storytest/test.sh ./test.sh` when StoryTest is a git submodule—and run:

```bash
./test.sh --max-tier 2
```

With default `dotnet test` verbosity, skipped tests are listed individually and counted in the summary line:

```text
Starting test execution, please wait...
A total of 1 test files matched the specified pattern.
  Skipped SuperflatWorldUnfilteredTierBootsWithZeroErrorsAndSuperflat [5 ms]
  Skipped SuperflatWorldFilteredTierGeneratesTerrainWithAllSubsystems [< 1 ms]
  Skipped StandardWorldTierGeneratesSeededTerrainAtOrAboveSeaLevel [< 1 ms]

Passed!  - Failed:     0, Passed:    62, Skipped:     3, Total:    65, Duration: 13 s - Delightful.StoryTest.Tests.dll (net10.0)
```

In code, `ServerOptions.MaxTier` is initialized once from `STORYTEST_MAX_TIER` (defaulting to `int.MaxValue`, meaning no limit) when `ServerOptions` is first accessed. Assign `ServerOptions.MaxTier` (for example, in `[AssemblyInitialize]`) to override the environment value for the process.

Each .NET test framework requires its own skip mechanism so skipped tests are reported as **Skipped** instead of **Failed** or silently **Passed**. StoryTest detects MSTest (`Assert.Inconclusive`), NUnit (`Assert.Ignore`), TUnit (`Skip.Test`), and xUnit v3 (`$XunitDynamicSkip$`) at runtime so skipping works automatically across those runners without requiring extra NuGet packages or per-test configuration. For xUnit v2 (which has no built-in dynamic skip exception) or custom runners, assign `options.SkipHandler` on the `ServerOptions` instance—for example, to call `Xunit.SkippableFact`'s `Skip.If(true, reason)`. See [TierSkippingTest.cs](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TierSkippingTest.cs) for examples.

For full launch/teardown benchmark ranges and methodology, see [architecture.md](architecture.md#measured-cold-vs-warm-startup-timings).

---

## 5. Server Lifecycle and Multi-Server Isolation

### Sharing vs. Isolating `TestServer` Instances

Tests can either create a fresh `TestServer` per test or share one `TestServer` across a test class or assembly. Always dispose every `TestServer` when finished so StoryTest shuts down background threads cleanly and deletes its temporary data folder.

- **Per-test `TestServer` (full isolation)**: Creating a `TestServer` inside a `using` statement gives each test a clean world, fresh mod state, and its own `ServerOptions`. After the first test warms up .NET, each fresh Tier 1 or Tier 2 server takes only a fraction of a second (see the tier table above).
- **Shared `TestServer` (amortized startup)**: Creating one `TestServer` in MSTest's `[AssemblyInitialize]` (or `[ClassInitialize]`) and calling `Dispose()` in `[AssemblyCleanup]` (or `[ClassCleanup]`) pays startup once across the entire suite. That works well for read-only tests and even for tests that modify world chunks (as Haven does), provided each test uses separate coordinates or resets modified chunks.

**Per-test isolated server (disposed by `using`):**

```csharp
[TestMethod]
public void IsolatedWorldTest() {
  // Each test can choose its own tier and vanilla asset allowlists.
  ServerOptions options = ServerOptions.EmptyWorld();
  options.AllowedBlockFiles = ["rock.json"];

  // 'using' calls Dispose() automatically when the test exits.
  using TestServer server = new(options);
  server.SetChunkDBThreadPaused(true);
  server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
  server.LoadChunksInline();

  Block granite = server.World.GetBlock(new AssetLocation("game:rock-granite"));
  Assert.IsNotNull(granite);
}
```

**Shared assembly-wide server (disposed in `[AssemblyCleanup]`):**

```csharp
[TestClass]
public class SharedServerFixture {
  public static TestServer Server { get; private set; }

  [AssemblyInitialize]
  public static void Init(TestContext _) {
    // Boot once for the entire test assembly with all needed vanilla files.
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "fence-free.json"];
    options.AllowedItemFiles = ["fruit.json"];
    Server = new TestServer(options);
  }

  [AssemblyCleanup]
  public static void Cleanup() {
    // Always dispose the shared server when the assembly finishes so
    // background threads stop cleanly and temporary data is removed.
    Server?.Dispose();
  }
}
```

### Running Multiple `TestServer` Instances

Vintage Story stores several process-wide static fields inside its server engine (`GamePaths.DataPath`, `Lang`, `TyronThreadPool`, its internal server logger, and its block/item/entity class registry). Because those statics are shared across the entire .NET process, only certain multi-server patterns are safe.

**Safe patterns:**

- **Separate operating-system processes**: Running multiple test `.csproj` projects in parallel under one `.slnx` solution with `dotnet test`, or launching separate `dotnet test` processes concurrently. Each process gets its own copies of Vintage Story's statics and its own isolated temporary folder under `storytest-data/`.
- **Sequential servers in the same process**: Creating and disposing one `TestServer` after another across tests (including per-test `using TestServer server = new();`), as long as each server is disposed before the next test starts.
- **Overlapping servers created sequentially on one thread using a create → use → dispose lifecycle**:
  1. **Create all servers** one after another on the same thread (with the same set of mods, class-registering `ModSystem`s, and language settings—differing vanilla asset allowlists such as in [VSItemsFiltered](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/LoadAssets.cs&q=VSItemsFiltered) and [VSBlocksFiltered](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/LoadAssets.cs&q=VSBlocksFiltered) are fine).
  2. **Use the servers**: Each `TestServer` keeps its own world map, loaded chunks, block/item registries, and in-memory save database, so inspecting assets or placing and modifying blocks in one server stays isolated from the others. Keep in mind that while multiple servers are alive, logs still route to whichever server was created last and all live servers share one temporary `GamePaths.DataPath` folder.
  3. **Dispose all servers together** once you are finished using them.

**Unsafe patterns (avoid these):**

- **In-process parallel test execution (`[assembly: Parallelize]` in MSTest, or parallel test classes/collections in xUnit and NUnit)**: Do not construct, run, or dispose `TestServer` instances concurrently on multiple threads inside the same test process. Concurrent threads collide on Vintage Story's process-global state:
  - **Shared server logger**: Vintage Story routes logs through one process-wide logger, so concurrent servers overwrite each other's logger, mix log entries across `server.Logger` assertions, and briefly null the logger during `Dispose()`.
  - **Shared class registry**: Constructing a `TestServer` replaces Vintage Story's global block/item/entity class registry, and disposing any `TestServer` clears it—which can crash another active server that creates or serializes blocks, items, block entities, or entities.
  - **Shared background thread pool (`TyronThreadPool`)**: Disposing one server clears `TyronThreadPool.Inst`'s shared running-task tracking while another server's background tasks may still be running.
  - **Shared language table (`Lang`)**: Startup mutates Vintage Story's non-thread-safe `Lang.AvailableLanguages` dictionary, and mixing different locale settings across concurrent tests overwrites global translations.
  - **Shared base directory (`AppDomain.CurrentDomain.BaseDirectory`)**: Server startup temporarily redirects the process base directory to `VINTAGE_STORY` while discovering mods, racing with other threads launching servers or reading `AppDomain.CurrentDomain.BaseDirectory`.
- **Overlapping servers with different mods, class-registering `ModSystem`s, or language settings**: Each new `TestServer` replaces Vintage Story's global class registry and `Lang` table with what that server loaded. If a second server omits a mod or `ModSystem` that registers block, item, block-entity, or entity classes (or changes language loading), it overwrites and shrinks or alters those globals for the first server. In particular, do not overlap `SuperflatWorld(false)`, `SuperflatWorld(true)`, or `StandardWorld(seed)` with `AssetsOnly()` or `EmptyWorld()` (or Tiers 4–5 with `SuperflatWorld(false)`)—Tiers 3–5 load `VSCreativeMod` and Tiers 4–5 reload `Lang` files via `Lang.Load`, whereas Tiers 1–2 do not.
- **Continuing active work on a surviving server after disposing an overlapping server on the same thread**: Even on a single thread, disposing the first server still clears Vintage Story's global class registry and resets `TyronThreadPool.Inst` (even though StoryTest keeps the shared `GamePaths.DataPath` folder alive and restores the logger for the surviving server). Always follow the create → use → dispose order above rather than doing world or registry work after disposing another server.

To speed up a large test suite safely, either share one `TestServer` across compatible tests using `[ClassInitialize]` / `[AssemblyInitialize]` (above) or split tests into 2–4 separate test `.csproj` projects in your solution so `dotnet test` runs each assembly in its own OS process in parallel.

---

## 6. Configuring `ServerOptions`

Every tier corresponds to a helper on [ServerOptions](../src/ServerOptions.cs):

| Tier | How to Configure | Notes |
| --- | --- | --- |
| **Tier 0** | `new ServerOptions().ValidateJsonFiles()` or `FindJsonErrors()` | Validates JSON syntax without creating a `TestServer`. |
| **Tier 1** | `new TestServer(ServerOptions.AssetsOnly())` | Loads mod code, assets, and recipes with zero background threads. |
| **Tier 2** | `new TestServer(ServerOptions.EmptyWorld())` | Adds an in-memory world, chunks, commands, entities, and lighting. |
| **Tier 3** | `new TestServer(ServerOptions.SuperflatWorld(false))` | Adds `VSCreativeMod`, all built-in worldgen `ModSystem`s, and minimal allowlisted files for real superflat ground. |
| **Tier 4** | `new TestServer(ServerOptions.SuperflatWorld(true))` | Loads all base-game assets, worldgen systems, superflat layers, and asset-manager `Lang.Load` files. |
| **Tier 5** | `new TestServer(ServerOptions.StandardWorld(seed))` | Full server with seeded `"standard"` survival world generation. |

Calling `new TestServer()` with no arguments uses `new ServerOptions()`, which is equivalent to **Tier 2** (`ServerOptions.EmptyWorld()`).

### Allowlisting Base-Game Assets

In Tiers 1–3 (`DisallowByDefault = true`), every asset from your mod loads automatically. Base-game survival assets load only when their base filename (without folder path) appears on `ServerOptions`. Two base-game categories—`AssetCategory.worldproperties` and `AssetCategory.config`—always load automatically because block variants and vanilla systems depend on them.

To find which filenames to allowlist, locate the asset's JSON file inside `$(VINTAGE_STORY)/assets/survival/` and match its top-level folder to the corresponding `ServerOptions` property:

- `assets/survival/blocktypes/.../<file>.json` → `options.AllowedBlockFiles`
- `assets/survival/itemtypes/.../<file>.json` → `options.AllowedItemFiles`
- `assets/survival/recipes/.../<file>.json` → `options.OtherAllowedAssetFiles[AssetCategory.recipes]`
- `assets/survival/entities/.../<file>.json` → `options.OtherAllowedAssetFiles[AssetCategory.entities]`
- `assets/survival/shapes/.../<file>.json` → `options.OtherAllowedAssetFiles[AssetCategory.shapes]`

Pass only the base filename, omitting subdirectories. For example, `game:fruit-blueberry` is defined in `assets/survival/itemtypes/food/fruit.json` (`"fruit.json"`), `game:rock-granite` is in `assets/survival/blocktypes/stone/rock.json` (`"rock.json"`), and the meaty stew recipe is in `assets/survival/recipes/cooking/meatystew.json` (`"meatystew.json"`):

```csharp
// Start from Tier 1 for fast asset-only tests and allowlist only the
// base-game files referenced by the test.
ServerOptions options = ServerOptions.AssetsOnly();
options.AllowedItemFiles = ["fruit.json", "egg.json"];
options.AllowedBlockFiles = ["rock.json", "bowl-meal.json"];
options.OtherAllowedAssetFiles[AssetCategory.recipes] = ["meatystew.json"];

using TestServer server = new(options);
```

On `ServerOptions.SuperflatWorld(false)`, add extra vanilla files with `.Add(...)` or `.UnionWith(...)` on `options.AllowedBlockFiles`, `options.AllowedItemFiles`, and `options.OtherAllowedAssetFiles[AssetCategory.worldgen]` rather than replacing those pre-populated collections.

Keep allowlists narrow when startup speed matters, or switch to `ServerOptions.SuperflatWorld(true)` when a test needs broad vanilla content. Avoid mixing unfiltered vanilla blocks with a narrow item allowlist, because vanilla blocks often resolve companion items or systems at startup. For example, `BlockCheeseCurdsBundle` throws when its cheese item is excluded, and `BlockSoil` (`soil.json`) requires `GenBlockLayers`.

### Filtering Vanilla `ModSystem`s

Each preset configures which built-in `VSEssentials`, `VSSurvivalMod`, and `VSCreativeMod` `ModSystem`s load:

- `ServerOptions.AssetsOnly()` runs 104 core content, recipe, and gameplay `ModSystem`s while excluding worldgen, weather, map, and background-thread systems (`PathfindingAsync`, `LeafBlockDecay`, `WorldMapManager`, `WeatherSystemServer`, and `ModStdWorldGen` subclasses).
- `ServerOptions.EmptyWorld()` runs 111 runtime `ModSystem`s (adding `RoomRegistry`, `PathfindSystem`, `PathfindingAsync`, `POIRegistry`, `EntityPartitioning`, `WeatherSystemServer`, `WorldMapManager`, `ModSystemBlockReinforcement`, `MechanicalPowerMod`, and more) while excluding standard-terrain worldgen (`ModStdWorldGen`, `GenMaps`, `GenLightSurvival`) and vanilla-block-dependent systems (`ModSystemSnowShoveling`, `ModSystemFireFromLightning`) that expect unfiltered `worldgen/*.json` or vanilla blocks.
- `ServerOptions.SuperflatWorld(false)` runs all 139 built-in server `ModSystem`s (including standard worldgen and `VSCreativeMod`'s superflat layers) on minimal allowlisted block, item, and worldgen files.
- `ServerOptions.SuperflatWorld(true)` enables all 139 built-in server `ModSystem`s alongside all vanilla assets and `Lang.Load` localization.
- `ServerOptions.StandardWorld(seed)` runs the same 139 built-in server `ModSystem`s and full vanilla assets as `SuperflatWorld(true)` with seeded `"standard"` survival terrain generation.

Tests can override individual `ModSystem` types on any preset using `AllowModSystems` and `DenyModSystems` (matched by inheritance; `AllowModSystems` takes precedence over `DenyModSystems`). Maintainers needing lower-level engine subsystem filtering can consult [architecture.md](architecture.md).

### Loading External Mods

Add file or directory paths to `ServerOptions.AdditionalModPaths` to load external mods into both `TestServer` and any paired `TestClient`. StoryTest inspects each path on disk automatically to decide how to load it:

- **Single mod file (`.zip`, `.dll`, or `.cs`)**: Loads only that file, without loading sibling files in the same directory.
- **Mod folder (a directory containing `modinfo.json`)**: Loads that directory directly in place as a single mod.
- **Mod search directory (a directory without `modinfo.json`)**: Searches that directory for mods (like Vintage Story's `--addModPath`), loading every mod file and mod folder inside it.

`TestServer` validates every entry before starting Vintage Story, throwing `FileNotFoundException` for missing paths and `ArgumentException` for null, whitespace, or unsupported file extensions. Both content mods and compiled code mods are supported: `.zip` archives are extracted into StoryTest's temporary per-test data directory (never your real Vintage Story cache), while mod folders on disk are read directly in place without copying. If a mod includes `worldconfig.json`, its default world configuration values are applied automatically on new worlds and can be overridden through `ServerOptions.ServerArgs.WorldConfiguration`. See [ExternalModsTest.cs](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ExternalModsTest.cs) for examples.

---

## 7. Inspecting and Forwarding Vintage Story Logs (`TestLogger`)

By default, `ServerOptions` uses [TestLogger](../src/TestLogger.cs), which captures every Vintage Story log message in memory without writing log files or cluttering test output. Through `server.Logger`, tests can inspect immutable snapshots of captured log entries, attach logs to failure messages with `FormatCapturedLogs()`, disable capture, or forward logs to test output.

To forward logs without passing a callback, call `options.LogToTestContext()` or `server.Logger.EnableTestContextLogging(replayCaptured)`. They check loaded assemblies at runtime for a supported test framework's static `TestContext` (MSTest 3.8+/4, NUnit 3/4, xUnit v3, or TUnit) without adding any test-framework dependency to StoryTest. If none is loaded, such as under xUnit v2 or older MSTest, they throw `InvalidOperationException`. In those frameworks, pass a writer callback directly to `options.LogTo(writeLine)` or `server.Logger.EnableOutput(writeLine, replayCaptured)`:

```csharp
ServerOptions options = new() { AllowedBlockFiles = ["rock.json"] };
// Optional: forward all startup and runtime logs immediately.
// options.LogToTestContext();
// Or pass an explicit writer (xUnit v2 ITestOutputHelper, Console, etc.):
// options.LogTo(output.WriteLine);

using TestServer server = new(options);

// Attach all captured Vintage Story logs to an assertion failure message
// (works in MSTest, xUnit, and NUnit while keeping passing tests quiet).
Block granite =
    server.World.GetBlock(new AssetLocation("game:rock-granite"));
Assert.IsNotNull(
    granite,
    "Expected game:rock-granite to load:\n" +
        server.Logger.FormatCapturedLogs());
ImmutableList<LogEntry> notifications =
    server.Logger.GetEntries(EnumLogType.Notification);

// Turn on output mid-test:
// - pass true to replay all previously captured logs plus future logs
// - pass false to emit only new logs going forward
server.Logger.EnableTestContextLogging(true);
// Generic equivalent:
// server.Logger.EnableOutput(output.WriteLine, true);

// Optional: disable in-memory string capture in long-running stress tests.
server.Logger.CaptureLogs = false;
```

In MSTest, you can also dump all captured logs to test output automatically whenever *any* assertion in a test fails—while keeping passing tests completely silent—by replaying captured logs inside `[TestCleanup]`:

```csharp
[TestClass]
public class MyModTests {
  // MSTest populates TestContext before each test and preserves
  // CurrentTestOutcome inside [TestCleanup].
  public TestContext TestContext { get; set; }
  private TestServer _server;

  [TestCleanup]
  public void Cleanup() {
    if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed) {
      // Replay every captured Vintage Story log line into the failed test's
      // output before disposing the server.
      _server?.Logger?.EnableTestContextLogging(true);
    }
    _server?.Dispose();
  }
}
```

---

## 8. Working With Worlds, Chunks, and Ticks

[TestServer](../src/TestServer.cs) exposes `Api` (`ICoreServerAPI`), `World` (`IWorldAccessor`), and `Logger` (`TestLogger`), plus deterministic helpers for chunk loading, saving, and tick stepping.

### Deterministic Chunk Loading and Saving

Normally, Vintage Story loads and saves chunks asynchronously on a background thread. Inside a unit test, waiting on background work causes timing races or flaky sleeps. StoryTest lets tests pause that background chunk worker and run pending chunk loads and saves immediately on the test thread:

```csharp
ServerOptions options = ServerOptions.EmptyWorld();
options.AllowedBlockFiles = ["rock.json"];
using TestServer server = new(options);

// StoryTest helper: pause background chunk loading/saving so chunk work only
// runs when this test triggers it.
server.SetChunkDBThreadPaused(true);

// Standard Vintage Story API: queue chunk column (0, 0) for loading (block
// (1, 1, 1) sits inside chunk column (0, 0)).
ICoreServerAPI sapi = server.Api;
sapi.WorldManager.LoadChunkColumnPriority(0, 0);
// StoryTest helper: process the queued chunk load immediately on this thread.
server.LoadChunksInline();

// Standard Vintage Story API: look up granite and place it at (1, 1, 1).
Block granite = server.World.GetBlock(new AssetLocation("game:rock-granite"));
BlockPos pos = new(1, 1, 1);
server.World.BlockAccessor.SetBlock(granite.Id, pos);

// StoryTest helper: flush modified chunks into in-memory save storage.
server.SaveGameInline();
// Standard Vintage Story API: unload chunk column (0, 0), then queue a reload.
sapi.WorldManager.UnloadChunkColumn(0, 0);
sapi.WorldManager.LoadChunkColumnPriority(0, 0);
// StoryTest helper: process the queued reload synchronously on this thread.
server.LoadChunksInline();

Assert.AreEqual(granite, server.World.BlockAccessor.GetBlock(pos));
```

- **`SetChunkDBThreadPaused(bool pause)`**: Pauses or resumes Vintage Story's background chunk loader and saver. When `pause` is `true`, it waits until background chunk work is fully paused and returns whether it was already paused.
- **`LoadChunksInline()`**: Processes queued chunk load requests synchronously on the test thread and runs their `OnLoaded` callbacks before returning, temporarily pausing background chunk loading if it was running.
- **`SaveGameInline()`**: Runs a world save immediately on the test thread and writes modified chunks into StoryTest's in-memory save storage. Call `SaveGameInline()` before `UnloadChunkColumn` to test save/unload/reload persistence.
- **`RunMainTasksUntil(int timeoutMillis, Func<bool> cond)`**: Repeatedly runs queued main-thread callbacks until `cond()` returns `true` or `timeoutMillis` elapses. Use this when waiting for asynchronous work such as block lighting updates or `PathfindingAsync` requests.
- **`FillBlocks(Cuboidi area, string blockCode)`**: Fills a cuboid region using `Cuboidi`'s half-open `[Min, Max)` bounds (inclusive of `Min`, exclusive of `Max`), automatically loading any unloaded overlapping chunk columns synchronously before filling, and returns the resolved `Block`. Pass a block code such as `"game:rock-granite"` or `"game:air"`; throws `ArgumentException` if the block code is not loaded.

### Stepping Server Ticks Deterministically

A live Vintage Story server targets roughly 30 ticks per second (about 33.3 ms per tick). Entity and block simulation systems update whenever more than 20 ms has elapsed since their previous tick. Waiting in real wall-clock time inside unit tests makes tests slow and sensitive to CPU scheduling jitter, so StoryTest freezes the server's clock after startup (`World.ElapsedMilliseconds` does not drift on its own) and lets you step the server's main loop deterministically:

- **`TestServer.StepTicks(int count, int stepMillis)`**: Executes `count` server main-loop ticks synchronously on the test thread. Each tick advances `World.ElapsedMilliseconds` by `stepMillis` simulated milliseconds. It then ticks elapsed server systems, fires game-tick listeners, and drains main-thread tasks. Game-tick listeners drive entity AI, gravity, `EntityPartitioning`, `WeatherSystemServer`, `MechanicalPowerMod`, and mod tick callbacks.
- **`TestServer.StepTicks(int count)`**: Convenience overload calling `StepTicks(count, 50)`—50 ms per tick (20 simulated ticks per second). Fifty milliseconds exceeds Vintage Story's 20 ms update interval so entity and block simulation run on every tick. It also stays well below physics's 400 ms per-tick cap, above which Vintage Story's physics loop discards excess substep time.

Pass a larger `stepMillis` (such as 100–250 ms) to advance AI cooldowns or long timers in fewer ticks, as shown in [WolfCatchesAndKillsHareInFencedPen](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/VanillaModSystemsTest.cs&q=WolfCatchesAndKillsHareInFencedPen). Pass a smaller value (such as 33 ms) when a test needs finer movement steps:

```csharp
ServerOptions options = ServerOptions.EmptyWorld();
using TestServer server = new(options);

// Advance simulated server time by 10 ticks of 100 ms (1 simulated second)
// without waiting in real wall-clock time.
server.StepTicks(10, 100);
```

---

## 9. Fake Players and Network Packets

### Creating Offline and Online Fake Players

- **`GetOrAddPlayer(string name, string uid)`**: Registers a player record without bringing the player online (returning the same `IServerPlayer` on repeat calls with the same `uid`; see [CanAddPlayers](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/LoadAssets.cs&q=CanAddPlayers)). Use this for permission checks, [block reinforcement ownership](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/VanillaModSystemsTest.cs&q=BlockReinforcementAddsAndConsumesStrength), or player-data lookups.
- **`ConnectPlayer(string name, string uid, Vec3d position)`**: Spawns the player entity at `position` and runs Vintage Story's real join handlers (`PlayerJoin`, `PlayerCreate` on first join, and `PlayerNowPlaying`) using a default `MockNetConnection` (see [ConnectPlayerSpawnsMarksPlayingAndUpdatesPosition](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestServerTest.cs&q=ConnectPlayerSpawnsMarksPlayingAndUpdatesPosition)). Works on Tier 1 (`AssetsOnly()`) for join/leave events, `WearableStats`, and default player inventories (`hotbar`, `backpack`, `character`, etc.) with zero background threads, while Tiers 2–5 add chunk/entity tracking, physics, and `CmdPlayer` (see [entity tracking, gravity, and player inventories](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerSystemsTest.cs&q=ServerSystemEntitySimulationAndPhysicsMoveSpawnedItemEntity), [live creature AI tracking](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/VanillaModSystemsTest.cs&q=WolfCatchesAndKillsHareInFencedPen), or [player roles and player-only chat commands](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/ServerSystemsTest.cs&q=CmdPlayerAndPlayerGroupsWorkWithFakePlayer)).
- **`DisconnectPlayer(ServerPlayer player)`**: Fires `PlayerLeave` and `PlayerDisconnect`, despawns the player entity, and clears the active client connection so a later `ConnectPlayer` call reconnects the same player cleanly (see [ConnectDisconnectAndReconnectTriggerJoinAndLeaveEvents](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestServerTest.cs&q=ConnectDisconnectAndReconnectTriggerJoinAndLeaveEvents)).

```csharp
ServerOptions options = ServerOptions.EmptyWorld();
options.AllowedBlockFiles = ["rock.json"];
using TestServer server = new(options);
server.SetChunkDBThreadPaused(true);
server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
server.LoadChunksInline();

// Bring an online player into the world so nearby dropped items are tracked
// and simulated by entity physics, and give the player an item stack.
IServerPlayer player =
    server.ConnectPlayer("tester", "uid-tester", new Vec3d(8.5, 3.0, 2.5));
Block granite = server.World.GetBlock(new AssetLocation("game:rock-granite"));
Assert.IsTrue(
    player.InventoryManager.TryGiveItemstack(new ItemStack(granite, 2)));
```

### Inspecting and Replying to Packets (`MockNetConnection`)

Pass a configured `MockNetConnection` to the 4-argument overload **`ConnectPlayer(string name, string uid, Vec3d position, NetConnection connection)`** to test network packets (see [MockNetConnectionReceivesPacketsAndPlacesGranite](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestServerTest.cs&q=MockNetConnectionReceivesPacketsAndPlacesGranite)):

- **`PacketReceived`** (or the 1-argument constructor callback): Runs synchronously for each non-ping server-to-client packet.
- **`SendToServer(Packet_Client packet)`**: Serializes a client-to-server packet and queues it for delivery on the next `StepTicks` call.
- **`PingPacketReceived`**: Runs for server ping packets and defaults to replying automatically so the player does not time out (see [MockNetConnectionAutoRepliesToPingsAndAvoidsTimeout](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestServerTest.cs&q=MockNetConnectionAutoRepliesToPingsAndAvoidsTimeout)). Replace it or set it to `null` to simulate a timed-out client.

---

## 10. Testing Client Code Headlessly (`TestClient`)

[TestClient](../src/TestClient.cs) runs Vintage Story's real client engine (`ICoreClientAPI`) attached to a live `TestServer`, with no game window, monitor, graphics card, or audio device required. Behind the scenes, StoryTest renders graphics offscreen (into memory rather than a visible window). It uses the host graphics card when available and falls back automatically to CPU rendering on graphics-less continuous integration (CI) machines.

Because Vintage Story resolves block and item JSON files on the server and sends the finished catalog to the client, `TestClient` always pairs with a `TestServer` instead of parsing JSON separately. See [Client-Server Message Flow](client-server-protocol.md) for the full message overview. `TestClient` automatically adapts to the paired server's tier.

### 3D Shapes and Texture Atlases (Tier 1+)

When paired with a Tier 1 `ServerOptions.AssetsOnly()` server, `TestClient` skips connecting a player and reads the server's resolved asset catalog directly from memory. It loads your mod's and allowlisted vanilla 3D [shapes](https://wiki.vintagestory.at/Modding:CompositeShape) and [textures](https://wiki.vintagestory.at/Modding:Textures). Those images are packed into a **texture atlas**, a large combined sheet holding hundreds of small block, item, or entity textures for fast rendering:

- **3D meshing (`Api.Tesselator` and `Api.TesselatorManager`)**: **Tessellation** converts a block's 3D JSON shape into triangle geometry stored in `MeshData`. Each mesh holds 3D vertex positions, triangle indices, texture atlas IDs, and 0.0–1.0 texture coordinates (UVs); call `TesselateBlock`, `GetCachedShape`, or `TesselateShape` to test custom shapes and block geometry.
- **Texture atlas lookups and runtime compositing (`Api.BlockTextureAtlas`)**: Query a texture's 0.0–1.0 `(x1, y1, x2, y2)` `TextureAtlasPosition` bounds inside the sheet via `GetPosition(...)`. Call `GetOrInsertTexture(CompositeTexture, ...)` to combine a base texture with layered `BlendedOverlayTexture` [composite textures](https://wiki.vintagestory.at/Modding:CompositeTexture) synchronously on the test thread, including blend modes such as `EnumColorBlendMode.ColorBurn`.
- **`ClientOptions` asset controls**: `TestClient` automatically runs Vintage Story's full client asset-loading pipeline—building the block, item, and entity texture atlases and loading **colormaps** (biome and seasonal tint maps used by ambient lighting and the world map) for whichever blocks, items, and entities the paired `TestServer` loaded. Vanilla shapes and textures are indexed lazily so *unreferenced* files are never read from disk, which keeps startup fast on filtered Tiers 1–3. Set `AllowedShapeFiles` or `AllowedTextureFiles` if a test needs to restrict vanilla files explicitly (if `AllowedTextureFiles` omits colormap textures, either include those texture filenames or exclude the colormap mod system via `DenyModSystems`).
- **Atlas sheet sizing (`MaxTextureAtlasSize`)**: Controls the edge length in pixels of each texture atlas sheet (default `4096`, clamped between `512` and the graphics driver's maximum texture size). If loaded textures fill one sheet, Vintage Story allocates additional atlas sheets automatically. If `MaxTextureAtlasSize` is set smaller than the width or height of any individual loaded texture, inserting that texture throws `InvalidOperationException`. Leave it at `4096` unless reducing memory usage on small tests or testing multi-atlas behavior.

See [TesselatesBlockShapesAndInsertsColorBurnTexture](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=TesselatesBlockShapesAndInsertsColorBurnTexture) for a complete Tier 1 meshing and layered-texture test.

### Player Interactions and Dialogs (Tier 2+)

When paired with `ServerOptions.EmptyWorld()` (Tier 2) or higher, `TestClient` also connects a real player over in-memory packets so chunks, entities, and inventories stay synchronized with `TestServer`:

- **Standard client APIs (`Api` and `World`)**: Call normal client APIs instead of building network packets by hand. Use `FindDialog<T>()` to look up a registered `GuiDialog`, and `TriggerHotKey(hotkeyCode)` to invoke built-in or mod hotkeys (such as `"inventorydialog"`, `"toolmodeselect"`, `"worldmapdialog"`, or `"handbook"`). Set `ClientOptions.SkipCharacterCreation = false` when testing the first-join character creation flow.
- **Simulated right-clicks (`RightClick`)**: Runs Vintage Story's real right-click flow, including crouch modifier sync and optional `holdMillis` duration. Call `RightClick(shiftKey, holdMillis)` to use only the active held item (such as eating food), `RightClick(blockSelection, shiftKey, holdMillis)` to click a block, or `RightClick(entitySelection, shiftKey, holdMillis)` to click an entity.
- **Synchronized ticking (`StepTicks`, `SyncWithServer`, `StepUntil`, and `RunMainTasksUntil`)**: `StepTicks(count, stepMillis)` drains incoming server packets, runs queued client tasks, ticks client systems, and updates in-world block targeting and right-click handling. `SyncWithServer(rounds, stepMillis)` alternates ticks on `TestServer` and `TestClient` so multi-step client-server exchanges complete deterministically. `StepUntil(condition, maxSteps, stepMillis, stepServer)` steps the client (and, by default, the paired server) until `condition()` returns `true` or `maxSteps` completes. `RunMainTasksUntil(timeoutMillis, cond)` repeatedly drains queued client main-thread tasks until `cond()` becomes `true` or `timeoutMillis` elapses.
- **Dialog hooks (`DialogOpened` and `DialogClosed`)**: Subscribe to capture `GuiDialog` instances opened in response to server packets or hotkeys—for example, catching `GuiDialogBlockEntityInventory` after right-clicking a chest.
- **Offscreen PNG dialog rendering (`RenderDialog`, `RenderDialogs`, `RenderDialogToPng`, and `RenderDialogsToPng`)**: Draws one or more opened `GuiDialog` instances in order through Vintage Story's real offscreen renderer and returns a disposable `RenderedDialog` (use `using`). Because all three texture atlases load automatically, rendered output includes both 2D elements and 3D previews—such as equipped clothing slots and the 3D Seraph. Inspect pixels with `GetPixel`, `CountDistinctColors`, and `GetMostCommonColors`, or encode lazily to disk with `SavePng`.
- **In-memory client logging (`Logger`)**: Captures client log entries in a `TestLogger` by default, with `ClientOptions.LogTo` and `LogToTestContext()` matching `TestServer.Logger`.

See [TestClientTest.cs](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs) for complete examples covering:

- **Player interactions (`RightClick` and hotkeys)**: [Synced blocks, hotkeys, and chest interaction](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=ConnectedClientSyncsBlocksTriggersHotKeyAndRightClicksChest), [held right-click eating food](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=HoldingRightClickEatsFoodIncreasesSaturationAndNutrition), and [crouch right-clicking a straw dummy entity](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=CrouchRightClickingStrawDummyEntityPicksItUp)
- **Inventory and container dialogs (PNG)**: [Chest inventory](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=RightClickingChestOpensAndRendersInventoryDialog), [backpack and 3×3 crafting grid](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=OpeningInventoryDialogRendersBackpackAndCraftingGridToPng), and [barrel liquid gauge and recipe preview](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=RightClickingBarrelOpensAndRendersLiquidAndRecipeDialogToPng)
- **Tool and recipe selectors (PNG)**: [Hammer-and-anvil tool mode picker](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=OpeningToolModeDialogForHammerOnAnvilRendersModesToPng) and [clay-forming recipe selector](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=CrouchRightClickingClayRendersRecipeSelectorToPng)
- **Character dialogs with 3D preview (PNG)**: [First-join character creation](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=ConnectPlayerFalseAndUnskippedCharacterCreation) and [character clothing tab](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=OpeningCharacterDialogRendersCharacterAndClothingTabToPng)
- **HUD elements (PNG)**: [Health, satiety, oxygen, and temporal gear HUD](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=HudStatbarRendersHealthSatietyOxygenAndTemporalGearToPng)
- **World map (PNG)**: [Terrain rendering and waypoints](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=OpeningWorldMapDialogRendersTerrainAndWaypointToPng)
- **Survival handbook (PNG)**: [Search and detail page with crafting recipes](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=OpeningSurvivalHandbookRendersSearchAndDetailToPng)

### Running Multiple `TestClient` Instances

Vintage Story stores core client state in process-wide statics—including the active platform host, hotkey bindings, compiled shader handles tied to one graphics context, player UID/settings, the sound catalog, and the client class registry. Because those statics are shared across the entire .NET process, `TestClient` is stricter about overlap than `TestServer`.

**Safe patterns:**

- **Separate operating-system (OS) processes**: Running multiple test `.csproj` projects in parallel under one `.slnx` solution with `dotnet test`, or launching separate `dotnet test` processes concurrently. Each process gets its own client statics and its own graphics context.
- **Sequential `TestClient` instances in the same process**: Creating and disposing one `TestClient` after another across tests, either with its own `TestServer` or sequentially against one shared `TestServer` (see [RepeatedClientCreationAndDisposalLeaveServerIntact](https://github-link.vercel.app/api?ghUrl=https://github.com/bluelightning32/storytest/blob/main/test/TestClientTest.cs&q=RepeatedClientCreationAndDisposalLeaveServerIntact)). Always dispose the previous `TestClient` before constructing the next.
- **One shared `TestClient` across sequential tests on one thread**: Creating one `TestServer` and `TestClient` pair in `[ClassInitialize]` or `[AssemblyInitialize]` and disposing `TestClient` *before* `TestServer` in cleanup, provided tests do not leave conflicting world or dialog state behind.
- **Multi-player tests with one `TestClient` plus `TestServer.ConnectPlayer(...)`**: When a test needs multiple online players in the same world, attach one `TestClient` for the player whose client behavior or dialog is under test, and connect the other players on the server via `TestServer.ConnectPlayer(...)`.

**Unsafe patterns (avoid these):**

- **Overlapping `TestClient` instances in the same process (even on one thread)**: Unlike `TestServer`'s narrow create → use → dispose overlap, two live `TestClient` instances cannot coexist in one process because Vintage Story stores the active platform host, compiled shader handles, hotkeys, settings, sound table, and client class registry in process-wide statics. Constructing a second `TestClient` before disposing the first throws `InvalidOperationException` and leaves the first client intact.
- **Driving `TestClient` and its paired `TestServer` from different threads**: Keep `TestServer` and its paired `TestClient` on the same thread. `new TestClient(...)`, `SyncWithServer(...)`, held `RightClick(..., holdMillis > 0)`, and `Dispose()` call directly into the paired `TestServer` (`ConnectClientPlayer`, `StepTicks`, `DisconnectPlayer`) on the caller's thread. Vintage Story binds server ticks and listener maintenance to `TestServer`'s creation thread via `RuntimeEnv.ServerMainThreadId`—running them on another thread logs race-condition errors in `ServerEventManager.AddGameTickListener` and throws `InvalidOperationException` in `CoreServerEventManager.prune`. In addition, tests call Vintage Story's unsynchronized `ServerMain`, `ICoreServerAPI`, and `IWorldAccessor` APIs directly, so a lock inside `TestServer` alone cannot make cross-thread `TestClient` and `TestServer` usage safe.
- **In-process parallel test execution**: Do not enable `[assembly: Parallelize]` in MSTest or parallel test classes/collections in xUnit or NUnit for `TestClient` tests. Concurrent clients collide on Vintage Story's process-wide client statics and thread-bound graphics context.

---

## 11. Generating Code Coverage Reports

Regular `dotnet test` runs do not need any extra coverage configuration. To collect code coverage with Coverlet, add the `coverlet.collector` NuGet package to your test project and run:

```bash
dotnet test --collect:"XPlat Code Coverage"
```

When the run finishes, `dotnet test` prints the path to the generated `coverage.cobertura.xml` file under `Attachments:`.

### Reading the Coverage Report

`coverage.cobertura.xml` breaks coverage down by assembly (`<package>`), class (`<class>`), method (`<method>`), and source line (`<line>`). Here is an excerpt from running Coverlet on [examples/vsmodtemplate/](../examples/vsmodtemplate/):

```xml
<package name="ExampleMod" line-rate="1" branch-rate="1" complexity="3">
  <classes>
    <class name="ExampleMod.ExampleModSystem"
           filename=".../ExampleMod/ExampleModSystem.cs"
           line-rate="1" branch-rate="1" complexity="3">
      <methods>
        <method name="PlaceGranite" line-rate="1" branch-rate="1">
          <lines>
            <line number="18" hits="1" branch="False" />
            <line number="19" hits="1" branch="False" />
            <line number="20" hits="1" branch="False" />
          </lines>
        </method>
      </methods>
    </class>
  </classes>
</package>
```

- **`line-rate` and `branch-rate`**: Fractions between 0 and 1 (so 1 means 100% covered and 0.75 means 75% covered).
- **`hits`**: How many times each line ran during the test suite (`hits="0"` marks an uncovered line).
- **HTML reports**: To browse highlighted source files instead of raw XML, install the .NET ReportGenerator tool (`dotnet tool install -g dotnet-reportgenerator-globaltool`) and run `reportgenerator -reports:"**/coverage.cobertura.xml" -targetdir:coveragereport`.

### Excluding Vintage Story Assemblies (`coverage.runsettings`)

Coverlet skips the test assembly itself by default, but it still reports coverage for every other instrumented DLL in the test output folder—including StoryTest and any copied Vintage Story DLLs. Add a `coverage.runsettings` file and pass `--settings coverage.runsettings` to keep the report focused on your mod:

```xml
<?xml version="1.0" encoding="utf-8"?>
<RunSettings>
  <DataCollectionRunSettings>
    <DataCollectors>
      <DataCollector friendlyName="XPlat code coverage">
        <Configuration>
          <Format>cobertura</Format>
          <Exclude>[Vintagestory*]*,[VS*]*,[storytest]*</Exclude>
        </Configuration>
      </DataCollector>
    </DataCollectors>
  </DataCollectionRunSettings>
</RunSettings>
```

### Mods Referencing Additional Vintage Story Libraries With `Private="false"`

Many Vintage Story mods—including `vsmodtemplate`—set `<Private>false</Private>` on Vintage Story DLL references so game libraries are not bundled into mod release zips. If your mod also references extra Vintage Story `Lib/` or `Mods/` DLLs (such as `0Harmony` or `cairo-sharp`) with `<Private>false</Private>`, tests still pass. However, **Coverlet silently skips your mod assembly, leaving it completely missing from `coverage.cobertura.xml` (or showing 0% coverage)**.

This happens because Coverlet inspects and instruments DLLs *before* StoryTest's runtime assembly resolver runs, so it can only resolve references copied beside the test DLL. You can confirm this is the cause in two ways:

1. Your mod's `<package name="YourMod">` entry is missing from `coverage.cobertura.xml` (or shows 0% coverage despite tests passing).
2. Running `dotnet test --collect:"XPlat Code Coverage" --diag:diag.log` writes lines like the following into `diag.datacollector.*.log`:

   ```text
   [coverlet]Preflight for module '.../YourMod.dll' reported UnresolvableDependencies.
   Failed to resolve assembly reference '0Harmony, ...': AssemblyResolutionException for '0Harmony, ...'.
   ```

To fix that, add `AssemblySearchPaths` and `CreateSymbolicLinksForCopyLocalIfPossible` to your test `.csproj`, and omit `<Private>false</Private>` on Vintage Story references in the test project:

```xml
<PropertyGroup>
  <!-- Use symlinks where supported so copied game DLLs do not waste disk space. -->
  <CreateSymbolicLinksForCopyLocalIfPossible>true</CreateSymbolicLinksForCopyLocalIfPossible>
  <!-- Let MSBuild locate transitive Vintage Story DLLs (such as 0Harmony or
  cairo-sharp) and place them beside the test DLL for Coverlet instrumentation. -->
  <AssemblySearchPaths>
    $(AssemblySearchPaths);$(VINTAGE_STORY);$(VINTAGE_STORY)/Lib;$(VINTAGE_STORY)/Mods
  </AssemblySearchPaths>
</PropertyGroup>
```

---

## 12. Troubleshooting Setup Failures

### Mod Blocks, Items, or Recipes Are `null` (Configuring `ASSET_ORIGINS`)

- **Symptom**: `server.Api.ModLoader.GetModSystem<MyModSystem>()` succeeds, so your mod's C# code loaded, but `server.World.GetBlock(...)` or `GetItem(...)` returns `null` for your mod's own assets. *(If a base-game `game:...` block or item is `null`, see the base-game allowlist item below.)*
- **Cause**: Either a typo or schema error in your JSON asset prevented it from loading, or StoryTest missed your **mod's own `assets/` directory**. *(Base Vintage Story assets load separately from `VINTAGE_STORY`.)*

Before changing asset paths, confirm whether StoryTest found your mod's `assets/` folder or whether a JSON typo caused the `null`:

1. Inspect `server.Logger.Entries` (or call `options.LogToTestContext()` / `options.LogTo(...)`) and find the `External Origins in load order:` notification. Every discovered mod asset root appears there prefixed with `arg@` (and is also returned by `new ServerOptions().ResolvePaths()`).
2. If your mod's parent folder containing `assets/` **is** listed as `arg@...`, StoryTest already found your folder. Check `server.Logger.Errors` and `server.Logger.Warnings` for JSON parse/schema errors or typos in the asset code, and run Tier 0 `ValidateJsonFiles()` to verify JSON syntax.
3. If your mod's folder is **missing** from `arg@...` (and from `ResolvePaths()`), your repository layout placed `assets/` outside the paths StoryTest searches.

For every loaded assembly, StoryTest checks these candidate parent directories for an `assets/` folder:

1. The assembly's own output directory (for example, `MyMod/bin/Debug/Mods/mod/` or `test/bin/Debug/net10.0/`).
2. The parent of `net*` (such as `test/bin/Debug/`) or the grandparent of `Mods/mod/` (such as `MyMod/bin/Debug/`).
3. If that folder is `Debug` or `Release`, its parent (`bin/`).
4. If that folder is `bin`, the project directory (`MyMod/` or `test/`) and `<project>/resources/`.
5. One level above the project directory (the repository root) and `<repo-root>/resources/`.

If your project uses a reasonable layout that StoryTest missed, please file a StoryTest issue so it can be added to auto-discovery. In the meantime, point StoryTest directly at the folder containing `assets/`—either via the `ASSET_ORIGINS` environment variable (paths separated by `:` on Linux/macOS or `;` on Windows) or via `ServerOptions.AssetOrigins`.

Note that relative paths passed to `Path.GetFullPath(...)` resolve against `Environment.CurrentDirectory`, which under `dotnet test` is the compiled test output directory (for example, `test/bin/Debug/net10.0/`), not your repository root:

```csharp
// Resolve relative to AppContext.BaseDirectory (e.g., test/bin/Debug/net10.0/)
// so four ".." steps climb back to the repository root's resources/ folder.
ServerOptions options = ServerOptions.AssetsOnly();
string resourcesDir =
    Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../resources"));
options.AssetOrigins = [resourcesDir];
using TestServer server = new(options);
```

### `GetModSystem<MyModSystem>()` Returns `null`

- **Symptom**: `TestServer` boots cleanly, but `server.Api.ModLoader.GetModSystem<MyModSystem>()` returns `null`.
- **Cause**: `modinfo.json` was missing from the test project's compiled output directory, so Vintage Story's mod loader did not treat that directory as a mod folder.
- **How to confirm via logs**: Inspect `server.Logger.Entries` (or call `options.LogToTestContext()` / `options.LogTo(...)`). When `modinfo.json` is missing, StoryTest logs:

  ```text
  No modinfo.json found in .../MyMod.Tests/bin/Debug/net10.0/; skipping test output directory from mod discovery.
  ```

  You will also see `Mods, sorted by dependency: game, survival` without your mod's `modid`.

Check your test project's build output directory on disk (for example, `MyMod.Tests/bin/Debug/net10.0/` or `test/bin/Debug/net10.0/`) and verify that **both** `modinfo.json` and your compiled mod DLL (`MyMod.dll`) are present side by side. If `modinfo.json` is missing, ensure your mod project marks `<Content Include="modinfo.json" CopyToOutputDirectory="PreserveNewest" />` (as in `vsmodtemplate`) or add the `CopyModInfo` `<Target>` shown in [BareMod.Tests.csproj](../examples/bare-csproj/test/BareMod.Tests.csproj).

### Missing or Invalid `VINTAGE_STORY` Environment Variable

- **Symptom (build time)**: `dotnet build` warns `MSB3245: Could not resolve this reference. Could not locate the assembly "VintagestoryAPI"` and fails with `CS0246: The type or namespace name 'Vintagestory' could not be found`.
- **Symptom (runtime)**: When `VINTAGE_STORY` is unset, constructing `TestServer` fails immediately with:

  ```text
  System.InvalidOperationException: The VINTAGE_STORY environment variable is not set. Set VINTAGE_STORY to your Vintage Story installation directory (the folder containing VintagestoryAPI.dll and assets/).
  ```

  When `VINTAGE_STORY` points to a nonexistent or invalid directory, constructing `TestServer` fails with:

  ```text
  System.InvalidOperationException: The VINTAGE_STORY environment variable points to '...', which does not look like a Vintage Story installation directory (expected VintagestoryAPI.dll and an assets/ folder).
  ```

  If a test loads a Vintage Story dependency before constructing `TestServer`, StoryTest also writes the same message to standard error prefixed with `StoryTest error:`.

- **Cause**: The `VINTAGE_STORY` environment variable is unset or does not point to a Vintage Story installation directory.
- **Fix**: Set `VINTAGE_STORY` to the directory containing `VintagestoryAPI.dll` and `assets/`, then restart your terminal or IDE so the updated environment variable takes effect.

### Base-Game Block or Item Is `null`, or a Vanilla Block Fails at Startup

- **Symptom**: `server.World.GetBlock(new AssetLocation("game:..."))` or `GetItem(...)` returns `null`, or a vanilla block logs a missing-item error during startup.
- **Cause**: Tiers 1–3 exclude base-game survival assets unless allowlisted on `ServerOptions` (see *Allowlisting Base-Game Assets* in Section 6 for the folder-to-property mapping). Some vanilla blocks also expect companion items or systems (such as `BlockCheeseCurdsBundle` expecting its cheese item, or `BlockSoil` in `soil.json` requiring `GenBlockLayers`).

For example, `game:rock-granite` is defined in `$(VINTAGE_STORY)/assets/survival/blocktypes/stone/rock.json`, and its drop `game:stone-granite` is defined in `$(VINTAGE_STORY)/assets/survival/itemtypes/resource/stone.json`:

```csharp
ServerOptions options = ServerOptions.EmptyWorld();
options.AllowedBlockFiles = ["rock.json"];
options.AllowedItemFiles = ["stone.json"];
using TestServer server = new(options);
```

If a test depends on many base-game files, switch to `ServerOptions.SuperflatWorld(true)` to load every vanilla asset together.

### `dotnet test` Fails With a Microsoft.Testing.Platform Error on .NET 10

- **Symptom**: Running `dotnet test` on a project using `MSTest.Sdk` fails with `Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK and later`.
- **Fix**: Add `<UseVSTest>true</UseVSTest>` inside `<PropertyGroup>` in your test `.csproj` (as shown in both `examples/` projects).

`MSTest.Sdk` 4.x defaults to Microsoft's newer Microsoft.Testing.Platform (MTP) runner, whereas .NET 10's `dotnet test` defaults to the classic VSTest runner unless you opt into MTP in a `global.json` file. Setting `<UseVSTest>true</UseVSTest>` tells `MSTest.Sdk` to run through VSTest instead, so `dotnet test`, Coverlet, and IDE test explorers all work out of the box without a `global.json`.
