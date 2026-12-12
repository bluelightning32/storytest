using System.Reflection;

using Vintagestory.Server;

namespace Delightful.StoryTest.Extensions;

public static class ServerSystemAutoSaveGameExtensions {
  extension(ServerSystemAutoSaveGame system) {
    public void DoAutoSave() {
      MethodInfo methodInfo =
          typeof(ServerSystemAutoSaveGame)
              .GetMethod("doAutoSave",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      methodInfo.Invoke(system, []);
    }
  }
}