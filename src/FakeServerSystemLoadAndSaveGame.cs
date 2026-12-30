using System.Reflection;

using Delightful.StoryTest.Extensions;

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
/// free-space checks pass during <c>SaveGameInline</c>, subscribes to
/// <c>OnWorldgenStartup</c>, and invokes <c>LoadSaveGame</c> on the wrapped
/// system.</para>
/// </summary>
public class FakeServerSystemLoadAndSaveGame : ForwardServerSystem {
  public FakeServerSystemLoadAndSaveGame(ServerSystem real) : base(real) {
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

    Server.ModEventManager.OnWorldgenStartup += OnWorldgenStartup;
    LoadSaveGame();
  }

  private void LoadSaveGame() {
    MethodInfo methodInfo = Real.GetType().GetMethod(
        "LoadSaveGame", BindingFlags.Instance | BindingFlags.NonPublic);
    methodInfo.Invoke(Real, []);
  }

  private void OnWorldgenStartup() {
    MethodInfo methodInfo = Real.GetType().GetMethod(
        "OnWorldgenStartup", BindingFlags.Instance | BindingFlags.Public);
    methodInfo.Invoke(Real, []);
  }
}