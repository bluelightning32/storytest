using System.Collections.Generic;

using Vintagestory.API.Common;

namespace Delightful.StoryTest;

// Roslynator false positive: RCS1263 does not recognize primary constructor
// parameters as valid targets for XML <param> tags.
#pragma warning disable RCS1263
/// <summary>
/// Filters the assets reported by an IAssetOrigin so that it only reports those
/// who came from a file in the allowlist. Assets are only included if they are
/// found by original and in allow.
/// </summary>
/// <param name="original">The input origin (place that has assets)</param>
/// <param name="allow">a list of filename bases (such as egg.json) to allow the
/// assets for</param>
internal class FilterOrigin(IAssetOrigin original,
                            Dictionary<AssetCategory, HashSet<string>> allow)
    : IAssetOrigin {
#pragma warning restore RCS1263
  private readonly IAssetOrigin _original = original;
  private readonly Dictionary<AssetCategory, HashSet<string>> _allow = allow;

  public string OriginPath => _original.OriginPath;

  public List<IAsset> GetAssets(AssetCategory category,
                                bool shouldLoad = true) {
    List<IAsset> assets = _original.GetAssets(category, shouldLoad);
    if (_allow.TryGetValue(category, out HashSet<string> allow)) {
      assets.RemoveAll((IAsset asset) => !allow.Contains(asset.Name));
    }
    return assets;
  }

  public List<IAsset> GetAssets(AssetLocation baseLocation,
                                bool shouldLoad = true) {
    List<IAsset> assets = _original.GetAssets(baseLocation, shouldLoad);
    if (_allow.TryGetValue(baseLocation.Category, out HashSet<string> allow)) {
      assets.RemoveAll((IAsset asset) => !allow.Contains(asset.Name));
    }
    return assets;
  }

  public bool
  IsAllowedToAffectGameplay() => _original.IsAllowedToAffectGameplay();

  public void LoadAsset(IAsset asset) => _original.LoadAsset(asset);

  public bool TryLoadAsset(IAsset asset) => _original.TryLoadAsset(asset);
}
