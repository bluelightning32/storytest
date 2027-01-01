using System;
using System.Reflection;

using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace Delightful.StoryTest.Extensions;

internal static class ClientCoreAPIExtensions {
  private static readonly FieldInfo ModLoaderField =
      typeof(ClientCoreAPI)
          .GetField("modLoader",
                    BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(ClientCoreAPI).FullName,
                                      "modLoader");

  extension(ClientCoreAPI api) {
    /// <summary>
    /// Sets <see cref="ClientCoreAPI"/>'s internal <c>modLoader</c> field
    /// (named <c>MutableModLoader</c> because
    /// <see cref="ClientCoreAPI.ModLoader"/> is read-only).
    /// </summary>
    public ModLoader MutableModLoader {
      // Use the already existing ClientCoreAPI.ModLoader getter.
      set => ModLoaderField.SetValue(api, value);
    }
  }
}
