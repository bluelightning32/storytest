using System;
using System.Reflection;

using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace Delightful.StoryTest.Extensions;

internal static class SystemModHandlerExtensions {
  private static readonly FieldInfo LoaderField =
      typeof(SystemModHandler)
          .GetField("loader", BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(SystemModHandler).FullName,
                                      "loader");

  extension(SystemModHandler handler) {
    /// <summary>
    /// Gets or sets <see cref="SystemModHandler"/>'s private <c>loader</c>
    /// field so base lifecycle hooks (<c>Dispose</c>, <c>OnAssetsLoaded</c>,
    /// <c>OnLevelFinalize</c>) operate on the test mod loader.
    /// </summary>
    public ModLoader Loader {
      get => (ModLoader)LoaderField.GetValue(handler);
      set => LoaderField.SetValue(handler, value);
    }
  }
}
