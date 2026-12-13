using System.Collections.Generic;
using System.Reflection;

using Vintagestory.Server;

namespace Delightful.StoryTest.Extensions;

public static class ServerMainExtensions {
  extension(ServerMain server) {
    public ChunkServerThread ChunkThread {
      get {
        FieldInfo fieldInfo =
            typeof(ServerMain)
                .GetField("chunkThread",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        return (ChunkServerThread)fieldInfo.GetValue(server);
      }
    }

    public ServerSystem[] Systems {
      get {
        FieldInfo systemsField =
            typeof(ServerMain)
                .GetField("Systems",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        return (ServerSystem[])systemsField.GetValue(server);
      }
      set {
        FieldInfo systemsField =
            typeof(ServerMain)
                .GetField("Systems",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        systemsField.SetValue(server, value);
      }
    }

    public List<ServerThread> ServerThreadLoops {
      get {
        FieldInfo systemsField =
            typeof(ServerMain)
                .GetField("ServerThreadLoops",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        return (List<ServerThread>)systemsField.GetValue(server);
      }
    }
  }
}