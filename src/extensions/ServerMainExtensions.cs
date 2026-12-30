using System.Collections.Generic;
using System.Reflection;

using Vintagestory.API.Server;
using Vintagestory.Common;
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

    /// <summary>
    /// Gets or sets the server's internal <see cref="GameCalendar"/> instance.
    /// </summary>
    public GameCalendar GameWorldCalendar {
      get {
        FieldInfo calendarField =
            typeof(ServerMain)
                .GetField("GameWorldCalendar",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        return (GameCalendar)calendarField.GetValue(server);
      }
      set {
        FieldInfo calendarField =
            typeof(ServerMain)
                .GetField("GameWorldCalendar",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        calendarField.SetValue(server, value);
      }
    }

    /// <summary>
    /// Waits for Vintage Story's asynchronous <c>BuildServerAssetsPacket</c>
    /// background task to finish before shutting down the server.
    /// </summary>
    public void WaitOnBuildServerAssetsPacket() {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("WaitOnBuildServerAssetsPacket",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      methodInfo.Invoke(server, []);
    }

    /// <summary>
    /// Transitions <see cref="ServerMain"/> to <paramref name="runPhase"/>,
    /// invoking the matching lifecycle hook on every active
    /// <see cref="ServerSystem"/>.
    /// </summary>
    /// <param name="runPhase">Target server run phase.</param>
    public void EnterRunPhase(EnumServerRunPhase runPhase) {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("EnterRunPhase",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      methodInfo.Invoke(server, [runPhase]);
    }
  }
}
