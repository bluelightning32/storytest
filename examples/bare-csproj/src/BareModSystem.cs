using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

// Optional when resources/modinfo.json is present (modinfo.json takes
// precedence in Vintage Story), so mods copying this example can omit this
// attribute unless they want the compiled DLL to be loadable standalone without
// modinfo.json. Included here so StoryTest's own tests can verify loading a
// zipped code mod whose DLL carries [assembly: ModInfo].
[assembly:ModInfo("Bare Csproj Example Mod", "baremod", Version = "1.0.0")]

namespace BareMod;

public class BareModSystem : ModSystem {
  public bool StartedOnServer { get; private set; }

  public override void StartServerSide(ICoreServerAPI api) {
    StartedOnServer = true;
  }

  /// <summary>
  /// Places a granite block at <paramref name="pos"/> and returns the placed
  /// block.
  /// </summary>
  public Block PlaceGranite(IWorldAccessor world, BlockPos pos) {
    Block granite = world.GetBlock(new AssetLocation("game:rock-granite"));
    world.BlockAccessor.SetBlock(granite.Id, pos);
    return world.BlockAccessor.GetBlock(pos);
  }
}
