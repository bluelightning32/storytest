using System;
using System.Reflection;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class SystemMouseInWorldInteractionsExtensions {
  private static readonly MethodInfo
      HandleMouseInteractionsBlockSelectedMethod =
          typeof(SystemMouseInWorldInteractions)
              .GetMethod("HandleMouseInteractionsBlockSelected",
                         BindingFlags.Instance | BindingFlags.NonPublic) ??
          throw new MissingMethodException(
              typeof(SystemMouseInWorldInteractions).FullName,
              "HandleMouseInteractionsBlockSelected");

  private static readonly MethodInfo
      HandleMouseInteractionsNoBlockSelectedMethod =
          typeof(SystemMouseInWorldInteractions)
              .GetMethod("HandleMouseInteractionsNoBlockSelected",
                         BindingFlags.Instance | BindingFlags.NonPublic) ??
          throw new MissingMethodException(
              typeof(SystemMouseInWorldInteractions).FullName,
              "HandleMouseInteractionsNoBlockSelected");

  private static readonly MethodInfo HandleHandInteractionMethod =
      typeof(SystemMouseInWorldInteractions)
          .GetMethod("HandleHandInteraction",
                     BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingMethodException(
          typeof(SystemMouseInWorldInteractions).FullName,
          "HandleHandInteraction");

  extension(SystemMouseInWorldInteractions miw) {
    /// <summary>
    /// Invokes <see cref="SystemMouseInWorldInteractions"/>'s private
    /// <c>HandleMouseInteractionsBlockSelected(float dt)</c> method so
    /// <see cref="TestClient.RightClick"/> can reuse Vintage Story's real
    /// block and held-item interaction handling without a 3D camera raycast.
    /// </summary>
    /// <param name="dt">Simulated frame delta time in seconds.</param>
    public void HandleMouseInteractionsBlockSelectedInternal(float dt) =>
        HandleMouseInteractionsBlockSelectedMethod.Invoke(miw, [dt]);

    /// <summary>
    /// Invokes <see cref="SystemMouseInWorldInteractions"/>'s private
    /// <c>HandleMouseInteractionsNoBlockSelected(float dt)</c> method so
    /// <see cref="TestClient.RightClick"/> can reuse Vintage Story's real
    /// held-item (or entity) interaction path when no block is selected.
    /// </summary>
    /// <param name="dt">Simulated frame delta time in seconds.</param>
    public void HandleMouseInteractionsNoBlockSelectedInternal(float dt) =>
        HandleMouseInteractionsNoBlockSelectedMethod.Invoke(miw, [dt]);

    /// <summary>
    /// Invokes <see cref="SystemMouseInWorldInteractions"/>'s private
    /// <c>HandleHandInteraction(float dt)</c> method so
    /// <see cref="TestClient.RightClick"/> drives Vintage Story's real
    /// release/step/cancel/stop phase
    /// (<c>OnBlockInteractCancel</c>/<c>Stop</c>,
    /// <c>OnHeldUseCancel</c>/<c>Stop</c>, and
    /// <c>StopBlockUse</c>/<c>StopHeldItemUse</c> packets).
    /// </summary>
    /// <param name="dt">Simulated frame delta time in seconds.</param>
    public void HandleHandInteractionInternal(float dt) =>
        HandleHandInteractionMethod.Invoke(miw, [dt]);
  }
}
