using System;
using System.Collections.Generic;
using System.Reflection;

using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace Delightful.StoryTest.Extensions;

internal static class ClientEventManagerExtensions {
  private static readonly FieldInfo GameTickListenersEntityField =
      typeof(EventManager)
          .GetField("GameTickListenersEntity",
                    BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(EventManager).FullName,
                                      "GameTickListenersEntity");

  extension(ClientEventManager eventManager) {
    /// <summary>
    /// Unregisters every entity game-tick listener registered on
    /// <paramref name="eventManager"/> whose delegate target is in
    /// <paramref name="excludedTargets"/> (and, when
    /// <c>SystemRenderParticles</c> is excluded, its owned
    /// <c>ParticleManager</c>).
    /// </summary>
    /// <param name="excludedTargets">Client system instances whose entity
    /// game-tick listeners should be removed.</param>
    public void RemoveGameTickListenersForTargets(
        HashSet<object> excludedTargets) {
      ArgumentNullException.ThrowIfNull(excludedTargets);
      bool excludeParticles = false;
      foreach (object target in excludedTargets) {
        if (target is SystemRenderParticles) {
          excludeParticles = true;
          break;
        }
      }
      List<GameTickListener> listeners =
          (List<GameTickListener>)GameTickListenersEntityField.GetValue(
              eventManager);
      List<long> toRemove = [];
      for (int i = 0; i < listeners.Count; i++) {
        GameTickListener listener = listeners[i];
        object target = listener?.Handler?.Target;
        if (target != null &&
            (excludedTargets.Contains(target) ||
             (excludeParticles && target is ParticleManager))) {
          toRemove.Add(listener.ListenerId);
        }
      }
      foreach (long id in toRemove) {
        eventManager.RemoveGameTickListener(id);
      }
    }
  }
}
