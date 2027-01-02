using System;

using Delightful.StoryTest.Extensions;

using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's client-side
/// <see cref="SystemModHandler"/>.</para>
///
/// <para>Required by <see cref="TestClient"/>: avoids reading
/// <c>ClientSettings.ModPaths</c>, waiting on online ModDB safety checks, or
/// relying on <c>GamePaths.Binaries</c> pointing at the game install
/// folder.</para>
///
/// <para>Delegates mod discovery, built-in loading, and asset filtering to
/// <see cref="ModLoaderHelper"/>, and stores the loader in the base class's
/// private <c>loader</c> field (via <see cref="SystemModHandlerExtensions"/>)
/// so inherited <see cref="SystemModHandler"/> methods—<c>OnAssetsLoaded()</c>
/// (<see cref="ModRunPhase.AssetsLoaded"/>, invoked by
/// <c>ClientSystemStartup.AfterAssetsLoaded()</c>), <c>OnLevelFinalize()</c>
/// (<see cref="ModRunPhase.AssetsFinalize"/>), and <c>Dispose()</c>—work
/// natively without overrides. <see cref="OnServerIdentificationReceived"/>
/// runs <see cref="ModRunPhase.Pre"/> and <see cref="ModRunPhase.Start"/>;
/// <see cref="RunModPhase"/> lets <see cref="TestClient"/> trigger
/// <see cref="ModRunPhase.Normal"/> (<c>StartClientSide</c>) when no
/// <c>ServerReady</c> packet is processed.</para>
/// </summary>
internal class FakeClientSystemModHandler : SystemModHandler {
  private readonly ClientMain _client;
  private readonly ServerOptions _serverOptions;
  private readonly ClientOptions _clientOptions;
  private readonly string _vsPath;
  private ModLoader _loader;

#pragma warning disable IDE0290 // Primary constructor triggers CS9107.
  public FakeClientSystemModHandler(ClientMain client,
                                    ServerOptions serverOptions,
                                    ClientOptions clientOptions, string vsPath)
      : base(client) {
    _client = client;
    _serverOptions = serverOptions;
    _clientOptions = clientOptions;
    _vsPath = vsPath;
  }
#pragma warning restore IDE0290

  public override void OnServerIdentificationReceived() {
    ModLoaderHelper.ModLoadOptions loadOptions =
        new(_vsPath, AppDomain.CurrentDomain.BaseDirectory,
            _serverOptions.LoadCreativeMod, TraceLog: false,
            ModLoaderHelper.ParseAdditionalModPaths(
                _serverOptions.AdditionalModPaths));
    _loader = ModLoaderHelper.CreateModLoader(_client.api, loadOptions,
                                              logSkippedSearchPath: false);
    _client.api.MutableModLoader = _loader;
    this.Loader = _loader;

    ModLoaderHelper.LoadAndFilterMods(
        _loader, _client.api, loadOptions,
        systemType =>
            _clientOptions.IsModSystemAllowed(systemType, _serverOptions));
    _client.textureSize = _loader.TextureSize;

    _loader.RunModPhase(ModRunPhase.Pre);
    _loader.RunModPhase(ModRunPhase.Start);

    ModLoaderHelper.WrapOriginsAndLoadAssets(
        _client.Platform.AssetManager, _loader, _client.Logger,
        _clientOptions.ResolveAllowLists(_serverOptions),
        _serverOptions.ResolvePaths(), _serverOptions.LoadLang,
        Lang.CurrentLocale);
  }

  /// <summary>
  /// Runs <paramref name="phase"/> on the underlying <see cref="ModLoader"/>
  /// (used by <see cref="TestClient"/> for <see cref="ModRunPhase.Normal"/>).
  /// </summary>
  internal void RunModPhase(ModRunPhase phase) { _loader?.RunModPhase(phase); }
}
