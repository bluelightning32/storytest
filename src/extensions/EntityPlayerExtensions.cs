using System;
using System.Reflection;

using Vintagestory.API.Common;

namespace Delightful.StoryTest.Extensions;

internal static class EntityPlayerExtensions {
  private static readonly FieldInfo TesselatingField =
      typeof(EntityPlayer)
          .GetField("tesselating",
                    BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(EntityPlayer).FullName,
                                      "tesselating");

  extension(EntityPlayer entityPlayer) {
    /// <summary>
    /// Gets whether <see cref="EntityPlayer"/>'s private <c>tesselating</c>
    /// flag is still <c>true</c> while its 3D mesh builds asynchronously on
    /// <c>TyronThreadPool</c>.
    /// </summary>
    public bool Tesselating => (bool)TesselatingField.GetValue(entityPlayer);
  }
}
