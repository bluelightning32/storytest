using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

using Vintagestory.API.Common;

namespace Delightful.StoryTest;

// Roslynator false positive: RCS1263 does not recognize primary constructor
// parameters as valid targets for XML <param> tags.
#pragma warning disable RCS1263
/// <summary>
/// <para>Wraps Vintage Story's <see cref="IAssetOrigin"/> implementations (such
/// as <c>FolderOrigin</c>) registered in
/// <c>AssetManager.CustomModOrigins</c>.</para>
///
/// <para>Optional in effect: <see cref="FakeServerSystemModHandler"/> wraps
/// every vanilla origin in this decorator, but setting
/// <see cref="ServerOptions.DisallowByDefault"/> to <c>false</c> (as in
/// <see cref="ServerOptions.SuperflatWorld"/> with <c>true</c>) disables
/// filtering and passes every vanilla asset through from the underlying origin
/// unmodified.</para>
///
/// <para>Filters <c>GetAssets</c> to base filenames in the category's allowlist
/// and returns <c>[]</c> immediately without scanning disk when the allowlist
/// is empty. Filtering avoids loading ~14,000 unneeded vanilla blocks and
/// ~4,400 items (cutting startup by ~30x over <c>SuperflatWorld(true)</c>) and
/// isolates tests from unlisted vanilla assets (verified by
/// <c>LoadAssets.VSItemsFiltered</c> and
/// <c>LoadAssets.VSBlocksFiltered</c>).</para>
/// </summary>
/// <param name="original">The input origin (place that has assets)</param>
/// <param name="allow">A map from asset category to allowed filename bases
/// (such as <c>egg.json</c>).</param>
internal class FilterOrigin(IAssetOrigin original,
                            Dictionary<AssetCategory, HashSet<string>> allow)
    : IAssetOrigin {
#pragma warning restore RCS1263
  private readonly IAssetOrigin _original = original;
  private readonly Dictionary<AssetCategory, HashSet<string>> _allow = allow;

  public string OriginPath => _original.OriginPath;

  public List<IAsset> GetAssets(AssetCategory category,
                                bool shouldLoad = true) {
    if (_allow.TryGetValue(category, out HashSet<string> allow)) {
      if (allow.Count == 0) {
        return [];
      }
      List<IAsset> assets = _original.GetAssets(category, shouldLoad);
      assets.RemoveAll((IAsset asset) => !allow.Contains(asset.Name));
      return assets;
    }
    return _original.GetAssets(category, shouldLoad);
  }

  public List<IAsset> GetAssets(AssetLocation baseLocation,
                                bool shouldLoad = true) {
    if (_allow.TryGetValue(baseLocation.Category, out HashSet<string> allow)) {
      if (allow.Count == 0) {
        return [];
      }
      List<IAsset> assets = _original.GetAssets(baseLocation, shouldLoad);
      assets.RemoveAll((IAsset asset) => !allow.Contains(asset.Name));
      return assets;
    }
    return _original.GetAssets(baseLocation, shouldLoad);
  }

  public bool
  IsAllowedToAffectGameplay() => _original.IsAllowedToAffectGameplay();

  public void LoadAsset(IAsset asset) => _original.LoadAsset(asset);

  public bool TryLoadAsset(IAsset asset) => _original.TryLoadAsset(asset);

  public bool TryResolveAsset(string filePath,
                              [NotNullWhen(true)] out IAsset asset) {
    // Delegate first to map the raw path to an AssetLocation.Category; both
    // FolderOrigin and PathOrigin resolve in memory without filesystem I/O.
    if (!_original.TryResolveAsset(filePath, out asset)) {
      return false;
    }
    if (_allow.TryGetValue(asset.Location.Category,
                           out HashSet<string> allow) &&
        !allow.Contains(asset.Name)) {
      asset = null;
      return false;
    }
    return true;
  }
}
