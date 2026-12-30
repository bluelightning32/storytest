using System.Linq;
using System.Reflection;

using Delightful.StoryTest.Extensions;

using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Common.Database;
using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's <c>internal</c>
/// <c>ServerSystemLoadAndSaveGame</c> by wrapping it with
/// <see cref="ForwardServerSystem"/>.</para>
///
/// <para>Required whenever savegame loading is enabled:
/// <see cref="TestServer"/> always substitutes this fake in
/// <c>MaybeReplaceServerSystem</c>, so users cannot run the real
/// <c>ServerSystemLoadAndSaveGame</c> through <see cref="ServerOptions"/>
/// (denying this system removes savegame loading altogether). Running with the
/// real system opens <c>VintagestoryData/Saves/default.vcdbs</c>, which fails
/// all 13 <c>TestServer</c> unit tests when <c>Saves/</c> does not exist
/// (<c>HaveWriteAccessFolder</c> aborts launch and <c>Dispose()</c> times out
/// for 10 seconds) or mutates a real savegame when <c>Saves/</c> exists.</para>
///
/// <para>Overrides <see cref="OnBeginConfiguration"/> to back
/// <c>ChunkServerThread.GameDatabase</c> with an in-memory
/// <see cref="FakeGameDbConnection"/>, sets a placeholder filename so
/// free-space checks pass during <c>SaveGameInline</c>, skips
/// <c>OnWorldgenStartup</c> when <c>ServerSystemSupplyChunks</c> is excluded
/// (Tier 1), and optionally pre-creates an empty <c>superflat</c> worldgen
/// handler so <c>TriggerInitWorldGen()</c> does not log a missing-worldgen
/// error when <c>VSCreativeMod</c> is excluded (Tier 2).</para>
/// </summary>
public class FakeServerSystemLoadAndSaveGame : ForwardServerSystem {
  private readonly bool _createEmptySuperflatHandler;

  /// <summary>
  /// Wraps <paramref name="real"/>, optionally pre-creating an empty
  /// <c>superflat</c> worldgen handler when <c>VSCreativeMod</c> is excluded.
  /// </summary>
  /// <param name="real">The real <c>ServerSystemLoadAndSaveGame</c>
  /// instance.</param>
  /// <param name="createEmptySuperflatHandler">True to pre-create an empty
  /// <c>superflat</c> worldgen handler so <c>TriggerInitWorldGen()</c> does not
  /// log a missing-worldgen error in Tier 2. Pass false in Tiers 3–4 so any
  /// missing superflat generator surfaces as an error rather than being
  /// silently masked.</param>
  public FakeServerSystemLoadAndSaveGame(ServerSystem real,
                                         bool createEmptySuperflatHandler)
      : base(real) {
    _createEmptySuperflatHandler = createEmptySuperflatHandler;
    ChunkServerThread chunkServerThread = Server.ChunkThread;
    for (int i = 0; i < chunkServerThread.serversystems.Length; ++i) {
      if (chunkServerThread.serversystems[i] == real) {
        chunkServerThread.serversystems[i] = this;
      }
    }
  }

  public override void OnBeginConfiguration() {
    Server.ChunkThread.GameDatabase = new GameDatabase(ServerMain.Logger) {
      Conn = new FakeGameDbConnection(),
      // Even though this file will never be opened, set a filename so that the
      // filesystem free space checks pass.
      MutableDatabaseFilename = "fakesave"
    };

    if (Server.Systems.Any(s => s.GetType().Name ==
                                "ServerSystemSupplyChunks")) {
      Server.ModEventManager.OnWorldgenStartup += OnWorldgenStartup;
    }
    LoadSaveGame();
  }

  private void LoadSaveGame() {
    MethodInfo methodInfo = Real.GetType().GetMethod(
        "LoadSaveGame", BindingFlags.Instance | BindingFlags.NonPublic);
    methodInfo.Invoke(Real, []);
  }

  private void OnWorldgenStartup() {
    if (_createEmptySuperflatHandler &&
        ((ICoreServerAPI)Server.Api).WorldManager.SaveGame.WorldType ==
            "superflat") {
      // The "superflat" worldgen handler is only missing in Tier 2
      // (EmptyWorld), where VSCreativeMod and StandardWorldGenModSystems are
      // excluded. Tiers 3 and 4 load VSCreativeMod's GenBlockLayersFlat and
      // pass false so a missing superflat generator surfaces as an error.
      // Pre-creating an empty handler intentionally does not register terrain
      // generation; it only suppresses TriggerInitWorldGen()'s missing-worldgen
      // error while ServerSystemSupplyChunks initializes worldgenHandler and
      // mapMiddleSpawnPos.
      Server.ModEventManager.GetOrCreateWorldGenHandler("superflat");
    }
    MethodInfo methodInfo = Real.GetType().GetMethod(
        "OnWorldgenStartup", BindingFlags.Instance | BindingFlags.Public);
    methodInfo.Invoke(Real, []);
  }
}
