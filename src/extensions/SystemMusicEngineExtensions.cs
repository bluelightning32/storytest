using System;
using System.Reflection;
using System.Threading;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class SystemMusicEngineExtensions {
  private static readonly FieldInfo InitialisingThreadField =
      GetNonPublicField("initialisingThread");
  private static readonly FieldInfo TrackLoaderField =
      GetNonPublicField("trackLoader");

  private static FieldInfo GetNonPublicField(string fieldName) {
    return typeof(SystemMusicEngine)
               .GetField(fieldName,
                         BindingFlags.Instance | BindingFlags.NonPublic) ??
           throw new MissingFieldException(typeof(SystemMusicEngine).FullName,
                                           fieldName);
  }

  extension(SystemMusicEngine musicEngine) {
    /// <summary>
    /// Joins <see cref="SystemMusicEngine"/>'s <c>initialisingThread</c> and
    /// <c>trackLoader</c> threads if started by
    /// <c>ClientSystemStartup.StartSlowLoadingMusicAndSounds()</c>.
    /// </summary>
    /// <param name="timeoutMs">Maximum wait per thread in milliseconds.</param>
    public void JoinThreads(int timeoutMs = 1000) {
      JoinThreadField(musicEngine, InitialisingThreadField, timeoutMs);
      JoinThreadField(musicEngine, TrackLoaderField, timeoutMs);
    }
  }

  private static void JoinThreadField(SystemMusicEngine musicEngine,
                                      FieldInfo field, int timeoutMs) {
    if (field.GetValue(musicEngine) is Thread thread && thread.IsAlive) {
      thread.Join(timeoutMs);
    }
  }
}
