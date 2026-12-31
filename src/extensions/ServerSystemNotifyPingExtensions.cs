using System;
using System.Reflection;

using Vintagestory.Server;

namespace Delightful.StoryTest.Extensions;

public static class ServerSystemNotifyPingExtensions {
  private static readonly FieldInfo PingTimerField =
      typeof(ServerSystemNotifyPing)
          .GetField("pingtimer",
                    BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(ServerSystemNotifyPing).FullName,
                                      "pingtimer");

  extension(ServerSystemNotifyPing system) {
    /// <summary>
    /// Gets or sets the private wall-clock <see cref="Timer"/> (which reads
    /// <see cref="DateTime.UtcNow"/>) pacing
    /// <c>ServerSystemNotifyPing.PingTimerTick</c>.
    /// </summary>
    public Timer PingTimer {
      get => (Timer)PingTimerField.GetValue(system);
      set => PingTimerField.SetValue(system, value);
    }
  }
}
