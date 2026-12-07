using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using Mono.Cecil;

using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.GameContent;
using Vintagestory.Server;

namespace Delightful.StoryTest;

public class TestServer : IDisposable {
  public ServerMain Server;
  public readonly ServerOptions Options;
  public IWorldAccessor World => Server.World;

  public ICoreServerAPI Api => (ICoreServerAPI)Server.Api;

  public TestServer() : this(new ServerOptions()) {}

  public TestServer(ServerOptions options) {
    Options = options;
    string vsPath = Environment.GetEnvironmentVariable("VINTAGE_STORY");

    SetVSAssetsPath(vsPath);

    // GamePaths.Logs points to a directory relative to the application base.
    // Even the NullLogger tries to archive old log files in the log directory.
    // So the directory must be created first.
    Directory.CreateDirectory(GamePaths.Logs);

    ServerMain.Logger = options.Logger;

    StartServerArgs serverArgs = new();
    string[] rawArgs = [];
    ServerProgramArgs programArgs = new();
    Server = new(serverArgs, rawArgs, programArgs,
                 false) {// This would normally be set by ServerProgram.Main.
                         exitState = new GameExitState()
    };

    FakeLaunch(vsPath);
  }

  public void Dispose() {
    Server.Dispose();
    GC.SuppressFinalize(this);
  }

  public ServerPlayer GetOrAddPlayer(string name, string uid) {
    if (Server.PlayersByUid.TryGetValue(uid, out ServerPlayer player)) {
      return player;
    }
    ServerWorldPlayerData fakeData = ServerWorldPlayerData.CreateNew(name, uid);
    player = new(Server, fakeData);
    ConnectedClient client =
        new(1) { Player = player, FallbackPlayerName = name };

    FieldInfo clientField = player.GetType().GetField(
        "client", BindingFlags.Instance | BindingFlags.NonPublic);
    clientField.SetValue(player, client);
    Server.PlayersByUid.Add(uid, player);
    return player;
  }

  /// <summary>
  /// Sets GamePaths.AssetsPath to the correct VS location. This path is only
  /// for the Vintage Story assets. It does not include any mod assets.
  /// </summary>
  /// <param name="vsPath">Location where Vintage Story is installed</param>
  static private void SetVSAssetsPath(string vsPath) {
    // When Vintage Story starts up normally, AssetsPath is set based
    // AppDomain.CurrentDomain.BaseDirectory. However, in a test environment,
    // that directory instead points to the test location.
    // AppDomain.CurrentDomain.BaseDirectory can be temporarily overwritten, but
    // GamePaths sets AssetsPath using a static constructor. So there's no good
    // opportunity to temporarily override it. So instead the variable must be
    // set using reflection.
    PropertyInfo assetsPathProp = typeof(GamePaths).GetProperty("AssetsPath");
    assetsPathProp.GetSetMethod(true).Invoke(null,
                                             [Path.Combine(vsPath, "assets")]);
  }

  /// <summary>
  /// This simulates ServerMain.Launch, but performs a subset of the
  /// functionality.
  /// </summary>
  /// <param name="vsPath"></param>
  private void FakeLaunch(string vsPath) {
    // This creates a ServerCoreAPI and sets server.api.
    _ = new ServerSystemModHandler(Server);
    ServerCoreAPI api = (ServerCoreAPI)Server.Api;

    Server.ModEventManager = new ServerEventManager(Server);
    Server.EventManager =
        new CoreServerEventManager(Server, Server.ModEventManager);
    Server.PlayerDataManager = new(Server) { PlayerDataByUid = [] };

    Server.AssetManager =
        new AssetManager(GamePaths.AssetsPath, EnumAppSide.Server);
    Server.AssetManager.InitAndLoadBaseAssets(api.Logger);

    Lang.Load(api.Logger, Server.AssetManager);
    Server.Config = new();
    Server.Config.InitializeRoles();

    // Usually set by ServerSystemLoadAndSaveGame
    SaveGame saveGame = SaveGame.CreateNew(Server.Config);
    FieldInfo saveGameDataField = Server.GetType().GetField(
        "SaveGameData", BindingFlags.Instance | BindingFlags.NonPublic);
    saveGameDataField.SetValue(Server, saveGame);

    FakeServerSystemModHandler fakeModHandler = FakeServerSystemModHandler.Install(Server, Options, vsPath);
    fakeModHandler.OnLoadAssets();
    fakeModHandler.Loader.RunModPhase(ModRunPhase.AssetsFinalize);

    // OnLoadedNative is usually called by ServerSystemBlockSimulation, but this
    // simplified server does not start that.
    foreach (Item item in Server.World.Items) {
      item.OnLoadedNative(api);
    }
    foreach (Block block in Server.World.Blocks) {
      block.OnLoadedNative(api);
    }

    IAsset sunlight =
        Server.AssetManager.Get("textures/environment/sunlight.png");
    FieldInfo gameWorldCalendarField = Server.GetType().GetField(
        "GameWorldCalendar", BindingFlags.Instance | BindingFlags.NonPublic);
    GameCalendar calendar = new(sunlight, 0, 1L);
    gameWorldCalendarField.SetValue(Server, calendar);
  }
}
