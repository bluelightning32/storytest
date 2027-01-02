using System;
using System.Collections.Generic;
using System.Reflection;

using Vintagestory.API.Common;
using Vintagestory.Common;

namespace Delightful.StoryTest.Extensions;

public static class ModContainerExtensions {
  private static readonly MethodInfo LoadModInfoMethod =
      typeof(ModContainer)
          .GetMethod("LoadModInfoFromModInfoAttribute",
                     BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingMethodException(typeof(ModContainer).FullName,
                                       "LoadModInfoFromModInfoAttribute");

  private static readonly MethodInfo SetInfoMethod =
      typeof(Mod).GetProperty("Info")?.GetSetMethod(nonPublic: true) ??
      throw new MissingMemberException(typeof(Mod).FullName, "Info");

  private static readonly MethodInfo SetWorldConfigMethod =
      typeof(Mod).GetProperty("WorldConfig")?.GetSetMethod(nonPublic: true) ??
      throw new MissingMemberException(typeof(Mod).FullName, "WorldConfig");

  extension(ModContainer modContainer) {
    /// <summary>
    /// Invokes Vintage Story's private
    /// <c>ModContainer.LoadModInfoFromModInfoAttribute</c> method to build
    /// <see cref="ModInfo"/> from a built-in mod assembly's
    /// <see cref="ModInfoAttribute"/>.
    /// </summary>
    public ModInfo LoadModInfoFromModInfoAttribute(
        ModInfoAttribute modInfoAttr, List<ModDependency> dependencies,
        out ModWorldConfiguration modWorldConfig) {
      object[] args = [modInfoAttr, dependencies, null];
      ModInfo result = (ModInfo)LoadModInfoMethod.Invoke(modContainer, args);
      modWorldConfig = (ModWorldConfiguration)args[2];
      return result;
    }

    /// <summary>
    /// Assigns <see cref="Mod.Info"/> via its non-public setter.
    /// </summary>
    public void SetInfo(ModInfo info) {
      SetInfoMethod.Invoke(modContainer, [info]);
    }

    /// <summary>
    /// Assigns <see cref="Mod.WorldConfig"/> via its non-public setter.
    /// </summary>
    public void SetWorldConfig(ModWorldConfiguration worldConfig) {
      SetWorldConfigMethod.Invoke(modContainer, [worldConfig]);
    }
  }
}
