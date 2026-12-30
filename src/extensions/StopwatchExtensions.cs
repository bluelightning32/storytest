using System;
using System.Diagnostics;
using System.Reflection;

namespace Delightful.StoryTest.Extensions;

/// <summary>
/// Internal reflection helpers for advancing <see cref="Stopwatch"/> instances
/// during deterministic tick stepping.
/// </summary>
internal static class StopwatchExtensions {
  private static readonly FieldInfo ElapsedField =
      typeof(Stopwatch).GetField("_elapsed", BindingFlags.Instance |
                                                 BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(Stopwatch).FullName, "_elapsed");

  extension(Stopwatch stopwatch) {
    /// <summary>
    /// Advances the stopwatch's accumulated elapsed time by
    /// <paramref name="milliseconds"/> so code reading
    /// <see cref="Stopwatch.ElapsedMilliseconds"/> (such as
    /// <c>ServerMain.ElapsedMilliseconds</c>) observes simulated time passing
    /// without sleeping in wall-clock time.
    /// </summary>
    public void AdvanceMilliseconds(long milliseconds) {
      long ticksToAdd =
          (long)Math.Round(milliseconds * (Stopwatch.Frequency / 1000.0));
      long current = (long)ElapsedField.GetValue(stopwatch);
      ElapsedField.SetValue(stopwatch, current + ticksToAdd);
    }
  }
}
