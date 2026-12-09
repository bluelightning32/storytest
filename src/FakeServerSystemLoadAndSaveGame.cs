using System.Reflection;

using Vintagestory.Common;
using Vintagestory.Common.Database;
using Vintagestory.Server;

namespace Delightful.StoryTest;

public class FakeServerSystemLoadAndSaveGame : ForwardServerSystem {
  public FakeServerSystemLoadAndSaveGame(ServerSystem real) : base(real) {
    ChunkServerThread chunkServerThread = ChunkThread;
    for (int i = 0; i < chunkServerThread.serversystems.Length; ++i) {
      if (chunkServerThread.serversystems[i] == real) {
        chunkServerThread.serversystems[i] = this;
      }
    }
  }

  public ChunkServerThread ChunkThread {
    get {
      FieldInfo fieldInfo = Server.GetType().GetField(
          "chunkThread", BindingFlags.Instance | BindingFlags.NonPublic);
      return (ChunkServerThread)fieldInfo.GetValue(Server);
    }
  }

  public GameDatabase GameDatabase {
    get {
      FieldInfo fieldInfo =
          typeof(ChunkServerThread)
              .GetField("gameDatabase",
                        BindingFlags.Instance | BindingFlags.NonPublic);
      return (GameDatabase)fieldInfo.GetValue(ChunkThread);
    }
    set {
      FieldInfo fieldInfo =
          typeof(ChunkServerThread)
              .GetField("gameDatabase",
                        BindingFlags.Instance | BindingFlags.NonPublic);
      fieldInfo.SetValue(ChunkThread, value);
    }
  }

  public IGameDbConnection GameDatabaseConn {
    get {
      FieldInfo fieldInfo =
          typeof(GameDatabase)
              .GetField("conn", BindingFlags.Instance | BindingFlags.NonPublic);
      return (IGameDbConnection)fieldInfo.GetValue(GameDatabase);
    }
    set {
      FieldInfo fieldInfo =
          typeof(GameDatabase)
              .GetField("conn", BindingFlags.Instance | BindingFlags.NonPublic);
      fieldInfo.SetValue(GameDatabase, value);
    }
  }

  public override void OnBeginConfiguration() {
    GameDatabase = new GameDatabase(ServerMain.Logger);
    GameDatabaseConn = new FakeGameDbConnection();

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