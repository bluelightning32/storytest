using System;
using System.Reflection;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class ShapeTesselatorManagerExtensions {
  private static readonly FieldInfo FinishedAsyncBlockTesselationField =
      typeof(ShapeTesselatorManager)
          .GetField("finishedAsyncBlockTesselation",
                    BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(ShapeTesselatorManager).FullName,
                                      "finishedAsyncBlockTesselation");

  extension(ShapeTesselatorManager manager) {
    /// <summary>
    /// Reads <c>ShapeTesselatorManager.finishedAsyncBlockTesselation</c>
    /// (incremented to <c>2</c> after both <c>TesselateBlocks_Async</c> and
    /// <c>TesselateBlocksForInventory_ASync</c> complete and enqueue
    /// <c>FinishInventoryMeshes</c>).
    /// </summary>
    public int FinishedAsyncBlockTesselation =>
        (int)FinishedAsyncBlockTesselationField.GetValue(manager);
  }
}
