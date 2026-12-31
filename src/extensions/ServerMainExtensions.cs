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

    /// <summary>
    /// Invokes Vintage Story's private <c>ServerMain.HandleRequestJoin</c>
    /// packet handler to initialize player metadata, notify
    /// <see cref="ServerSystem.OnPlayerJoin"/>, fire <c>PlayerJoin</c> (and
    /// <c>PlayerCreate</c> for new players), broadcast player data, and notify
    /// <see cref="ServerSystem.OnPlayerJoinPost"/>.
    /// </summary>
    public void HandleRequestJoin(Packet_Client packet,
                                  ConnectedClient client) {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("HandleRequestJoin",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      methodInfo.Invoke(server, [packet, client]);
    }

    /// <summary>
    /// Invokes Vintage Story's private <c>ServerMain.HandleClientLoaded</c>
    /// packet handler to transition the client to
    /// <see cref="EnumClientState.Connected"/> and fire
    /// <c>PlayerNowPlaying</c>.
    /// </summary>
    public void HandleClientLoaded(Packet_Client packet,
                                   ConnectedClient client) {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("HandleClientLoaded",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      methodInfo.Invoke(server, [packet, client]);
    }

    /// <summary>
    /// Invokes Vintage Story's private <c>ServerMain.HandlePlayerReady</c>
    /// packet handler to transition the client to
    /// <see cref="EnumClientState.Playing"/> and fire <c>PlayerReady</c>.
    /// </summary>
    public void HandlePlayerReady(Packet_Client packet,
                                  ConnectedClient client) {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("HandlePlayerReady",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      methodInfo.Invoke(server, [packet, client]);
    }
  }
}
