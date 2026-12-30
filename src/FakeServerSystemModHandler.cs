using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using Mono.Cecil;

using Vintagestory.API.Common;
using Vintagestory.Common;
using Vintagestory.GameContent;
using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's <see cref="ServerSystemModHandler"/>.</para>
///
/// <para>Required: <see cref="TestServer"/> always substitutes this fake in
/// <c>MaybeReplaceServerSystem</c> so users cannot run the real
/// <see cref="ServerSystemModHandler"/>. Running with the real system fails all
/// 13 <c>TestServer</c> unit tests inside <c>ModCompilationContext</c> with
/// <c>Referenced library not found: Mods/VSCreativeMod.dll</c> because
/// <c>GamePaths.Binaries</c> points to the test output directory instead of the
/// Vintage Story installation directory.</para>
///
/// <para>Redirects <c>APP_CONTEXT_BASE_DIRECTORY</c> to
/// <c>$(VINTAGE_STORY)</c> while constructing <see cref="ModLoader"/>,
/// explicitly loads <c>VSEssentials</c> and <c>VSSurvivalMod</c> without
/// double-loading copied DLLs, wraps vanilla origins in
/// <see cref="FilterOrigin"/>, registers <c>CustomAppOrigins</c>, and skips
/// <c>Lang.Load</c> so translation keys echo as fallback.</para>
/// </summary>
// Sealed to satisfy RCS1225 (private constructor).
sealed class FakeServerSystemModHandler : ServerSystemModHandler {
  private readonly ServerMain _server;
  private readonly ServerOptions _options;
  private readonly string _vsPath;
  public Action OnLoadAssetsDone = null;

  private static readonly Type BaseType = typeof(ServerSystemModHandler);

  public ModLoader Loader {
    get {
      FieldInfo systemsField = BaseType.GetField(
          "loader", BindingFlags.Instance | BindingFlags.NonPublic);
      return (ModLoader)systemsField.GetValue(this);
    }
  private
    set {
      FieldInfo systemsField = BaseType.GetField(
          "loader", BindingFlags.Instance | BindingFlags.NonPublic);
      systemsField.SetValue(this, value);
    }
  }

  private FakeServerSystemModHandler(ServerMain server, ServerOptions options,
                                     string vsPath)
      : base(server) {
    _server = server;
    _options = options;
    _vsPath = vsPath;
  }

  public static FakeServerSystemModHandler
  Install(ServerMain server, ServerOptions options, string vsPath) {
    // Constructing a ServerSystemModHandler (including a
    // FakeServerSystemModHandler) sets server.Api. If server.Api is already
    // non-null, restore the old value after constructing the
    // FakeServerSystemModHandler.
    ServerCoreAPI originalApi = (ServerCoreAPI)server.Api;
    FakeServerSystemModHandler result = new(server, options, vsPath);
    if (originalApi is not null) {
      FieldInfo apiField = server.GetType().GetField(
          "api", BindingFlags.Instance | BindingFlags.NonPublic);
      apiField.SetValue(server, originalApi);
    }
    return result;
  }

  public override void OnLoadAssets() {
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
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", _vsPath);
    Loader = new(_server.Api, [testModDir], _server.progArgs.TraceLog);
    // Reset the AppDomain.CurrentDomain.BaseDirectory.
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", null);

    FieldInfo modLoaderField = _server.Api.GetType().GetField(
        "modLoader", BindingFlags.Instance | BindingFlags.NonPublic);
    modLoaderField.SetValue(_server.Api, Loader);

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

      ModContainer modContainer = new(new FileInfo(modType.Assembly.Location),
                                      _server.Api.Logger, true);
      object[] args =
          [info, new List<Vintagestory.API.Common.ModDependency>(), null];
      ModInfo modInfo =
          (ModInfo)loadModInfoFromModInfoAttribute.Invoke(modContainer, args);
      infoProperty.GetSetMethod(true).Invoke(modContainer, [modInfo]);
      mods.Add(modContainer);
    }
    // Add the project's mod to the list.
    List<ModContainer> discoveredMods = Loader.LoadModInfos();
    // In case the Vintage Story mods were copied to the test directory, remove
    // them from the discovered mods. Any builtin VS mods are explicitly loaded
    // above.
    foreach (ModContainer mod in discoveredMods) {
      mod.Unpack(Loader.UnpackPath);
      mod.AssemblyFiles.RemoveAll(AssemblyHasModInfoAttribute);
    }
    mods.AddRange(discoveredMods);

    Loader.LoadMods(mods);

    FieldInfo enabledSystemsField = Loader.GetType().GetField(
        "enabledSystems", BindingFlags.Instance | BindingFlags.NonPublic);
    List<ModSystem> enabledSystems =
        (List<ModSystem>)enabledSystemsField.GetValue(Loader);

    // Skip because it tries to register a game tick listener.
    enabledSystems.Remove(
        Loader.GetModSystem<ModSystemItemRendererOptimizer>());
    // Skip because it tries to register a game tick listener.
    enabledSystems.Remove(Loader.GetModSystem<Vintagestory.GameContent.Mechanics
                                                  .MechanicalPowerMod>());
    // Skip because it tries to use the world block accessor.
    enabledSystems.Remove(Loader.GetModSystem<ClothManager>());

    Loader.RunModPhase(ModRunPhase.Pre);

    Loader.RunModPhase(ModRunPhase.Start);

    for (int i = 0; i < _server.AssetManager.CustomModOrigins.Count; ++i) {
      _server.AssetManager.CustomModOrigins[i] =
          new FilterOrigin(_server.AssetManager.CustomModOrigins[i],
                           _options.ResolveAllowLists());
    }
    foreach (string path in _options.ResolvePaths()) {
      _server.AssetManager.CustomAppOrigins.Add(new FolderOrigin(path));
    }
    _server.AssetManager.AddExternalAssets(_server.Api.Logger, Loader);

    Loader.RunModPhase(ModRunPhase.AssetsLoaded);
    OnLoadAssetsDone?.Invoke();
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