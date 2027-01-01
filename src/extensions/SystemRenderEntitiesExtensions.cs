using System;
using System.Reflection;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class SystemRenderEntitiesExtensions {
  private static readonly MethodInfo OnBeforeRenderMethod =
      typeof(SystemRenderEntities)
          .GetMethod("OnBeforeRender",
                     BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingMethodException(typeof(SystemRenderEntities).FullName,
                                       "OnBeforeRender");

  extension(SystemRenderEntities renderEntities) {
    /// <summary>
    /// Invokes <see cref="SystemRenderEntities"/>'s private
    /// <c>OnBeforeRender(float dt)</c> method to trigger player shape
    /// tessellation and animation joint updates before rendering 3D character
    /// dialogs.
    /// </summary>
    /// <param name="dt">Simulated frame delta time in seconds.</param>
    public void OnBeforeRenderInternal(float dt) =>
        OnBeforeRenderMethod.Invoke(renderEntities, [dt]);
  }
}
