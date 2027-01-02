using System;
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
    /// Reads the in-memory <see cref="Packet_Server"/> wrapping
    /// <see cref="Packet_ServerAssets"/> built by
    /// <c>ServerMain.BuildServerAssetsPacket</c>. Call
    /// <see cref="WaitOnBuildServerAssetsPacket"/> first.
    /// </summary>
    internal Packet_Server GetServerAssetsServerPacket() {
      // ServerMain.serverAssetsPacket is a private byte[] compressed with a
      // 4-byte framing prefix via Compression.CompressOffset4.
      object value =
          typeof(ServerMain)
              .GetField("serverAssetsPacket",
                        BindingFlags.Instance | BindingFlags.NonPublic)
              ?.GetValue(server);
      if (value is byte[] compressed && compressed.Length > 4) {
        byte[] uncompressed =
            Compression.Decompress(compressed, 4, compressed.Length - 4);
        Packet_Server serverPacket = new();
        Packet_ServerSerializer.DeserializeBuffer(
            uncompressed, uncompressed.Length, serverPacket);
        return serverPacket;
      }
      throw new InvalidOperationException(
          "ServerMain.serverAssetsPacket was not populated after " +
          "WaitOnBuildServerAssetsPacket().");
    }

    /// <summary>
    /// Invokes Vintage Story's private
    /// <c>ServerMain.CreatePacketIdentification</c> helper to build a
    /// <c>Packet_ServerIdentification</c> (packet id 1) in memory.
    /// </summary>
    internal Packet_Server CreatePacketIdentification(
        bool controlServerPrivilege) {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("CreatePacketIdentification",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      return (Packet_Server)methodInfo.Invoke(server, [controlServerPrivilege]);
    }

    /// <summary>
    /// Invokes Vintage Story's internal <c>ServerMain.WorldMetaDataPacket</c>
    /// helper to build a <c>Packet_WorldMetaData</c> (packet id 21) in memory.
    /// </summary>
    internal Packet_Server WorldMetaDataPacket() {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("WorldMetaDataPacket",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      return (Packet_Server)methodInfo.Invoke(server, []);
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
    /// Invokes Vintage Story's private
    /// <c>ServerMain.SendServerIdentification</c> helper to send
    /// <c>Packet_ServerIdentification</c> (packet id 1) to a connecting client.
    /// </summary>
    internal void SendServerIdentification(ServerPlayer player) {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("SendServerIdentification",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      methodInfo.Invoke(server, [player]);
    }

    /// <summary>
    /// Invokes Vintage Story's private <c>ServerMain.SendServerReady</c> helper
    /// to send <c>Packet_ServerReady</c> (packet id 73) to a connecting client.
    /// </summary>
    internal void SendServerReady(ServerPlayer player) {
      MethodInfo methodInfo =
          typeof(ServerMain)
              .GetMethod("SendServerReady",
                         BindingFlags.Instance | BindingFlags.NonPublic);
      methodInfo.Invoke(server, [player]);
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
