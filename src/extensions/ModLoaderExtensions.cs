using System;
using System.Collections.Generic;
using System.Reflection;

using Vintagestory.API.Common;
using Vintagestory.Common;

namespace Delightful.StoryTest.Extensions;

public static class ModLoaderExtensions {
  private static readonly FieldInfo EnabledSystemsField =
      typeof(ModLoader).GetField(
          "enabledSystems", BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(ModLoader).FullName,
                                      "enabledSystems");

  extension(ModLoader loader) {
    /// <summary>
    /// Gets the private mutable <c>ModLoader.enabledSystems</c> list used to
    /// filter <see cref="ModSystem"/>s after <c>LoadMods</c>.
    /// </summary>
    public List<ModSystem> EnabledSystems =>
        (List<ModSystem>)EnabledSystemsField.GetValue(loader);
  }
}
