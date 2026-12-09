using System.Reflection;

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

  public override void OnBeginConfiguration() {
    // Prevent the system from trying to read the save game from disk. Create an
    // in-memory save game instead.
    SaveGame saveGame = SaveGame.CreateNew(Server.Config);
    FieldInfo saveGameDataField = Server.GetType().GetField(
        "SaveGameData", BindingFlags.Instance | BindingFlags.NonPublic);
    saveGameDataField.SetValue(Server, saveGame);
  }

  public override void OnFinalizeAssets() {
    // TODO: remove the override after server.WorldMap.All is initialized.
  }
}