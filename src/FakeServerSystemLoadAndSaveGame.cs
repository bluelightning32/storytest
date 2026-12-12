using System.Reflection;

using Delightful.StoryTest.Extensions;

using Vintagestory.Common;
using Vintagestory.Common.Database;
using Vintagestory.Server;

namespace Delightful.StoryTest;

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