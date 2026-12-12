using System.Reflection;

using Vintagestory.Common;
using Vintagestory.Server;

namespace Delightful.StoryTest.Extensions;

public static class ChunkServerThreadExtensions {
  extension(ChunkServerThread thread) {

    public GameDatabase GameDatabase {
      get {
        FieldInfo fieldInfo =
            typeof(ChunkServerThread)
                .GetField("gameDatabase",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        return (GameDatabase)fieldInfo.GetValue(thread);
      }
      set {
        FieldInfo fieldInfo =
            typeof(ChunkServerThread)
                .GetField("gameDatabase",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        fieldInfo.SetValue(thread, value);
      }
    }
  }
}