using System;
using System.Reflection;

using Vintagestory.Client;
using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class GuiScreenRunningGameExtensions {
  private static readonly FieldInfo RunningGameField =
      typeof(GuiScreenRunningGame)
          .GetField("runningGame",
                    BindingFlags.Instance | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(GuiScreenRunningGame).FullName,
                                      "runningGame");

  extension(GuiScreenRunningGame screen) {
    /// <summary>
    /// Gets the private <see cref="ClientMain"/> instance owned by
    /// <paramref name="screen"/>.
    /// </summary>
    public ClientMain RunningGame =>
        (ClientMain)RunningGameField.GetValue(screen);
  }
}
