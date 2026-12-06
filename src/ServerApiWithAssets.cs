using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using Mono.Cecil;

using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.Common;
using Vintagestory.GameContent;
using Vintagestory.Server;

namespace Delightful.StoryTest;

static public class ServerApiWithAssets {
  public static TestServer Create(ServerOptions options) {
    string vsPath = Environment.GetEnvironmentVariable("VINTAGE_STORY");

    PropertyInfo assetsPathProp = typeof(GamePaths).GetProperty("AssetsPath");
    assetsPathProp.GetSetMethod(true).Invoke(null,
                                             [Path.Combine(vsPath, "assets")]);
    // Even the NullLogger tries to archive old log files in the log directory.
    Directory.CreateDirectory(GamePaths.Logs);
    ServerMain.Logger = options.Logger;

    StartServerArgs serverArgs = new();
    string[] rawArgs = [];
    ServerProgramArgs programArgs = new();
    ServerMain server = new(serverArgs, rawArgs, programArgs, false) {
      // This would normally be set by ServerProgram.Main.
      exitState = new GameExitState()
    };
    // This creates a ServerCoreAPI and sets server.api.
    _ = new ServerSystemModHandler(server);
    ServerCoreAPI api = (ServerCoreAPI)server.Api;

    server.ModEventManager = new ServerEventManager(server);
    server.EventManager =
        new CoreServerEventManager(server, server.ModEventManager);
    server.PlayerDataManager = new(server) { PlayerDataByUid = [] };

    server.AssetManager =
        new AssetManager(GamePaths.AssetsPath, EnumAppSide.Server);
    server.AssetManager.InitAndLoadBaseAssets(api.Logger);

    Lang.Load(api.Logger, server.AssetManager);
    server.Config = new();
    server.Config.InitializeRoles();
    SaveGame saveGame = SaveGame.CreateNew(server.Config);
    FieldInfo saveGameDataField = server.GetType().GetField(
        "SaveGameData", BindingFlags.Instance | BindingFlags.NonPublic);
    saveGameDataField.SetValue(server, saveGame);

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
    ModLoader loader = new(api, [testModDir], server.progArgs.TraceLog);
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

    for (int i = 0; i < server.AssetManager.CustomModOrigins.Count; ++i) {
      server.AssetManager.CustomModOrigins[i] = new FilterOrigin(
          server.AssetManager.CustomModOrigins[i], options.ResolveAllowLists());
    }
    foreach (string path in options.ResolvePaths()) {
      server.AssetManager.CustomAppOrigins.Add(new FolderOrigin(path));
    }

    server.AssetManager.AddExternalAssets(api.Logger, loader);

    loader.RunModPhase(ModRunPhase.AssetsLoaded);
    loader.RunModPhase(ModRunPhase.AssetsFinalize);

    // OnLoadedNative is usually called by ServerSystemBlockSimulation, but this
    // simplified server does not start that.
    foreach (Item item in server.World.Items) {
      item.OnLoadedNative(api);
    }
    foreach (Block block in server.World.Blocks) {
      block.OnLoadedNative(api);
    }

    IAsset sunlight =
        server.AssetManager.Get("textures/environment/sunlight.png");
    FieldInfo gameWorldCalendarField = server.GetType().GetField(
        "GameWorldCalendar", BindingFlags.Instance | BindingFlags.NonPublic);
    GameCalendar calendar = new(sunlight, 0, 1L);
    gameWorldCalendarField.SetValue(server, calendar);
    return new(server);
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
