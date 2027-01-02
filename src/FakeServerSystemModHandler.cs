using System;
using System.Linq;
using System.Reflection;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Common;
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
/// <para>Delegates shared mod discovery, built-in loading, and asset filtering
/// to <see cref="ModLoaderHelper"/>, skips offline ModDB HTTP safety-list
/// fetches during <see cref="OnBeginConfiguration"/>, and runs the server mod
/// lifecycle phases.</para>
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

  public override void OnBeginConfiguration() {
    // Skip ServerSystemModHandler's background ModDbUtil.LoadBlockedModsAsync
    // HTTP call so offline and sandboxed unit tests do not emit 403 retries.
    IServerEventAPI eventApi = ((ICoreServerAPI)_server.Api).Event;
    MethodInfo onServerStage = eventApi.GetType().GetMethod(
        "OnServerStage",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    onServerStage.Invoke(eventApi, [EnumServerRunPhase.Configuration]);
  }

  public override void OnLoadAssets() {
    ModLoaderHelper.ModLoadOptions loadOptions = new(
        _vsPath, AppDomain.CurrentDomain.BaseDirectory,
        _options.LoadCreativeMod, _server.progArgs.TraceLog,
        ModLoaderHelper.ParseAdditionalModPaths(_options.AdditionalModPaths));
    Loader = ModLoaderHelper.CreateModLoader(_server.Api, loadOptions,
                                             logSkippedSearchPath: true);

    FieldInfo modLoaderField = _server.Api.GetType().GetField(
        "modLoader", BindingFlags.Instance | BindingFlags.NonPublic);
    modLoaderField.SetValue(_server.Api, Loader);

    ModLoaderHelper.LoadAndFilterMods(Loader, _server.Api, loadOptions,
                                      _options.IsModSystemAllowed);

    InitializeNewWorldConfig();

    Loader.RunModPhase(ModRunPhase.Pre);

    ModLoaderHelper.WrapOriginsAndLoadAssets(
        _server.AssetManager, Loader, _server.Api.Logger,
        _options.ResolveAllowLists(), _options.ResolvePaths(),
        _options.LoadLang, _server.Config.ServerLanguage);

    Loader.RunModPhase(ModRunPhase.Start);
    Loader.RunModPhase(ModRunPhase.AssetsLoaded);
    OnLoadAssetsDone?.Invoke();
  }

  private void InitializeNewWorldConfig() {
    if (((ICoreServerAPI)_server.Api)
            .WorldManager.SaveGame is not SaveGame saveGame ||
        !saveGame.IsNewWorld) {
      return;
    }

    // Check PlayStyle before calling SaveGame.SetNewWorldConfig: it calls
    // WorldConfig.selectPlayStyle, which throws NullReferenceException if no
    // loaded mod defines that playstyle.
    string playStyle = _server.Config.WorldConfig.PlayStyle;
    if (playStyle != null &&
        !Loader.Mods.Any(m => m.WorldConfig?.PlayStyles?.Any(
                             p => p.Code == playStyle) is true)) {
      throw new InvalidOperationException(
          $"PlayStyle '{playStyle}' is not defined by any loaded mod. " +
          (playStyle == "creativebuilding" && !_options.LoadCreativeMod
               ? "Set ServerOptions.LoadCreativeMod = true or use a " +
                     "survival PlayStyle such as 'surviveandbuild'."
               : "Check ServerOptions.ServerArgs.PlayStyle."));
    }
    SaveGame.SetNewWorldConfig(saveGame, _server);
  }
}
