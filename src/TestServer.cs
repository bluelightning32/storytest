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
    SaveGame saveGame = SaveGame.CreateNew(Server.Config);
    FieldInfo saveGameDataField = Server.GetType().GetField(
        "SaveGameData", BindingFlags.Instance | BindingFlags.NonPublic);
    saveGameDataField.SetValue(Server, saveGame);

    // AppDomain.CurrentDomain.BaseDirectory points to something like
    // "source/test/bin/Debug/net10.0". The mod loader expects mods to either be
    // in zip files or subdirectories with a modinfo.json. The project mod DLL
    // and modinfo.json were copied to the net10.0 directory. Adding its parent
    // directory to the search path causes ModLoader.LoadModInfos to view
    // net10.0 as the mod's subdirectory and load the project DLL from there.
    string testModDir =
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..");

    // The ModLoader constructor calls the ModCompilationContext constructor.
    // That constructor loads some VS DLLs. It loads them from
    // GamePaths.Binaries, which is hardcoded to
    // AppDomain.CurrentDomain.BaseDirectory, expecting that to be the
    // VS installation directory. AppDomain.CurrentDomain.BaseDirectory can be
    // set with `AppDomain.CurrentDomain.SetData` or `AppContext.SetData`.
    // `AppContext.SetData` is preferred because it was introduced later.
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", vsPath);
    ModLoader loader = new(api, [testModDir], Server.progArgs.TraceLog);
    // Reset the AppDomain.CurrentDomain.BaseDirectory.
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", null);

    FieldInfo modLoaderField = api.GetType().GetField(
        "modLoader", BindingFlags.Instance | BindingFlags.NonPublic);
    modLoaderField.SetValue(api, loader);

    Type[] loadMods =
        [typeof(Vintagestory.ServerMods.Core), typeof(SurvivalCoreSystem)];

    MethodInfo loadModInfoFromModInfoAttribute =
        typeof(ModContainer)
            .GetMethod("LoadModInfoFromModInfoAttribute",
                       BindingFlags.Instance | BindingFlags.NonPublic);
    PropertyInfo infoProperty = typeof(Mod).GetProperty("Info");
    List<ModContainer> mods = [];
    foreach (Type modType in loadMods) {
      ModInfoAttribute info =
          modType.Assembly.GetCustomAttribute<ModInfoAttribute>();

      ModContainer modContainer =
          new(new FileInfo(modType.Assembly.Location), api.Logger, true);
      object[] args =
          [info, new List<Vintagestory.API.Common.ModDependency>(), null];
      ModInfo modInfo =
          (ModInfo)loadModInfoFromModInfoAttribute.Invoke(modContainer, args);
      infoProperty.GetSetMethod(true).Invoke(modContainer, [modInfo]);
      mods.Add(modContainer);
    }
    // Add the project's mod to the list.
    List<ModContainer> discoveredMods = loader.LoadModInfos();
    // In case the Vintage Story mods were copied to the test directory, remove
    // them from the discovered mods. Any builtin VS mods are explicitly loaded
    // above.
    foreach (ModContainer mod in discoveredMods) {
      mod.Unpack(loader.UnpackPath);
      mod.AssemblyFiles.RemoveAll(AssemblyHasModInfoAttribute);
    }
    mods.AddRange(discoveredMods);

    loader.LoadMods(mods);

    FieldInfo enabledSystemsField = loader.GetType().GetField(
        "enabledSystems", BindingFlags.Instance | BindingFlags.NonPublic);
    List<ModSystem> enabledSystems =
        (List<ModSystem>)enabledSystemsField.GetValue(loader);

    // Skip because it tries to register a game tick listener.
    enabledSystems.Remove(
        loader.GetModSystem<ModSystemItemRendererOptimizer>());
    // Skip because it tries to register a game tick listener.
    enabledSystems.Remove(loader.GetModSystem<Vintagestory.GameContent.Mechanics
                                                  .MechanicalPowerMod>());
    // Skip because it tries to use the world block accessor.
    enabledSystems.Remove(loader.GetModSystem<ClothManager>());

    loader.RunModPhase(ModRunPhase.Pre);
    loader.RunModPhase(ModRunPhase.Start);

    for (int i = 0; i < Server.AssetManager.CustomModOrigins.Count; ++i) {
      Server.AssetManager.CustomModOrigins[i] = new FilterOrigin(
          Server.AssetManager.CustomModOrigins[i], Options.ResolveAllowLists());
    }
    foreach (string path in Options.ResolvePaths()) {
      Server.AssetManager.CustomAppOrigins.Add(new FolderOrigin(path));
    }

    Server.AssetManager.AddExternalAssets(api.Logger, loader);

    loader.RunModPhase(ModRunPhase.AssetsLoaded);
    loader.RunModPhase(ModRunPhase.AssetsFinalize);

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

  private static bool AssemblyHasModInfoAttribute(string path) {
    AssemblyDefinition assemblyDefinition =
        AssemblyDefinition.ReadAssembly(path);
    foreach (CustomAttribute attribute in assemblyDefinition.CustomAttributes) {
      if (attribute.AttributeType.FullName ==
          typeof(ModInfoAttribute).FullName) {
        return true;
      }
    }
    return false;
  }
}
