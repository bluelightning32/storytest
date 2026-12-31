using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace ExampleMod;

public class ExampleModSystem : ModSystem {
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
