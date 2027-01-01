using System;
using System.Net;

using Vintagestory.API.Common;
using Vintagestory.Client;
using Vintagestory.Common;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's TCP/loopback
/// <see cref="NetConnection"/> (<c>TcpNetConnection</c> or
/// <c>DummyNetConnection</c>) with an in-memory bidirectional loopback
/// connection.</para>
///
/// <para>Optional: used by default when calling the 3-argument
/// <see cref="TestServer.ConnectPlayer(string, string,
/// Vintagestory.API.MathTools.Vec3d)"/> overload so server pings receive
/// replies automatically. Pass a configured instance to the 4-argument overload
/// when a test needs to inspect non-ping server-to-client packets via
/// <see cref="PacketReceived"/>, handle or disable server pings via
/// <see cref="PingPacketReceived"/>, or reply with client-to-server packets via
/// <see cref="SendToServer"/>.</para>
///
/// <para>Deserializes outgoing server bytes (decompressing when needed) into
/// <see cref="Packet_Server"/> and invokes <see cref="PingPacketReceived"/> for
/// <c>Packet_ServerIdEnum.Ping</c> or <see cref="PacketReceived"/> for all
/// other packets. <see cref="SendToServer"/> serializes a
/// <see cref="Packet_Client"/> and queues it onto the attached
/// <see cref="MockNetServer"/> so the server processes it through its normal
/// <c>PacketParsingLoop</c> and packet handlers on the next
/// <see cref="TestServer.StepTicks"/>.</para>
/// </summary>
public class MockNetConnection : NetConnection {
  private readonly IPEndPoint _endPoint = new(IPAddress.Loopback, 0);
  private MockNetServer _server;

  /// <summary>
  /// Raised synchronously whenever the server sends a non-ping
  /// <see cref="Packet_Server"/> to this client connection.
  /// </summary>
  public event Action<Packet_Server> PacketReceived;

  /// <summary>
  /// Raised synchronously with the decompressed outgoing server packet payload
  /// so an attached <see cref="MockNetClient"/> can forward raw frames to a
  /// headless <c>TestClient</c> without double deserializing.
  /// </summary>
  internal Action<byte[]> RawPacketReceived;

  /// <summary>
  /// Invoked synchronously whenever the server sends
  /// <c>Packet_ServerIdEnum.Ping</c> to this connection. Defaults to replying
  /// with <c>ClientPackets.PingReply()</c> via <see cref="SendToServer"/> so
  /// <c>ServerSystemNotifyPing</c> keeps the connection alive without setting
  /// <c>IsSinglePlayerClient</c>. Chain additional handlers with <c>+=</c>,
  /// replace it with a custom handler, or set it to <c>null</c> to simulate a
  /// timed-out client.
  /// </summary>
  public Action<Packet_Server> PingPacketReceived { get; set; }

  /// <summary>
  /// Creates a <see cref="MockNetConnection"/> with no initial
  /// <see cref="PacketReceived"/> subscriber and the default ping auto-reply
  /// handler on <see cref="PingPacketReceived"/>.
  /// </summary>
  public MockNetConnection() { PingPacketReceived = ReplyToPing; }

  /// <summary>
  /// Creates a <see cref="MockNetConnection"/>, keeps the default
  /// <see cref="PingPacketReceived"/> auto-reply handler, and subscribes
  /// <paramref name="onPacketReceived"/> to <see cref="PacketReceived"/>.
  /// </summary>
  /// <param name="onPacketReceived">Callback invoked for each non-ping server
  /// packet sent to this connection.</param>
  public MockNetConnection(Action<Packet_Server> onPacketReceived) : this() {
    ArgumentNullException.ThrowIfNull(onPacketReceived);
    PacketReceived += onPacketReceived;
  }

  private void ReplyToPing(Packet_Server _) {
    if (_server != null && client != null) {
      SendToServer(ClientPackets.PingReply());
    }
  }

  internal void Attach(MockNetServer server) {
    ArgumentNullException.ThrowIfNull(server);
    _server = server;
  }

  /// <summary>
  /// Serializes <paramref name="packet"/> and queues it for delivery to the
  /// server on the next tick (<see cref="TestServer.StepTicks"/>).
  /// </summary>
  /// <param name="packet">The client packet to send.</param>
  public void SendToServer(Packet_Client packet) {
    ArgumentNullException.ThrowIfNull(packet);
    SendRawToServer(Packet_ClientSerializer.SerializeToBytes(packet));
  }

  internal void SendRawToServer(byte[] data) {
    if (_server == null || client == null) {
      throw new InvalidOperationException(
          "MockNetConnection is not attached to a connected player. Pass it " +
          "to TestServer.ConnectPlayer before calling SendToServer.");
    }

    _server.Enqueue(new NetIncomingMessage {
      Type = NetworkMessageType.Data, SenderConnection = this, message = data,
      messageLength = data.Length, originalMessageLength = data.Length
    });
  }

  public override IPEndPoint RemoteEndPoint() => _endPoint;

  public override EnumSendResult Send(byte[] data, bool compressed = false) {
    if (data == null || data.Length == 0 ||
        (RawPacketReceived == null && PacketReceived == null &&
         PingPacketReceived == null)) {
      return EnumSendResult.Ok;
    }

    byte[] payload = compressed ? Compression.Decompress(data) : data;
    RawPacketReceived?.Invoke(payload);
    if (PacketReceived == null && PingPacketReceived == null) {
      return EnumSendResult.Ok;
    }

    Packet_Server packet = new();
    Packet_ServerSerializer.DeserializeBuffer(payload, payload.Length, packet);
    if (packet.Id == Packet_ServerIdEnum.Ping) {
      PingPacketReceived?.Invoke(packet);
    } else {
      PacketReceived?.Invoke(packet);
    }
    return EnumSendResult.Ok;
  }

  public override EnumSendResult HiPerformanceSend(BoxedPacket box,
                                                   ILogger logger,
                                                   bool compressionAllowed) {
    byte[] bytes =
        PreparePacketForSending(box, compressionAllowed, out bool compressed);
    return SendPreparedPacket(bytes, compressed, logger);
  }

  public override byte[] PreparePacketForSending(BoxedPacket box,
                                                 bool compressionAllowed,
                                                 out bool compressed) {
    box.LengthSent = box.Length;
    compressed = false;
    return box.buffer == null ? [] : box.buffer[..box.Length];
  }

  public override EnumSendResult SendPreparedPacket(byte[] packet,
                                                    bool compressed,
                                                    ILogger logger) {
    return Send(packet, compressed);
  }

  public override bool EqualsConnection(NetConnection connection) {
    return ReferenceEquals(this, connection);
  }

  public override void Shutdown() {}

  public override void Close() {}
}
