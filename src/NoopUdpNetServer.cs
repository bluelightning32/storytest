using System.Collections.Generic;
using System.Net;

using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Common.Network.Packets;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's <c>UdpNetServer</c> /
/// <c>DummyUdpNetServer</c> as a <see cref="UNetServer"/> in
/// <c>ServerMain.UdpSockets[0..1]</c>.</para>
///
/// <para>Optional for offline and connect-only tests; required when
/// disconnecting online fake players because
/// <c>ServerUdpNetwork.OnPlayerDisconnect</c> calls
/// <c>server.UdpSockets[0].Remove(player)</c> (when
/// <c>IsSinglePlayerClient</c> is <c>true</c>) or
/// <c>server.UdpSockets[1].Remove(player)</c> (when <c>false</c>), throwing a
/// <c>NullReferenceException</c> when <c>UdpSockets</c> entries are
/// <c>null</c> (and <c>DummyUdpNetServer.Remove</c> throws
/// <c>KeyNotFoundException</c> for TCP-only fake clients).</para>
///
/// <para>Implements all <see cref="UNetServer"/> endpoints and lifecycle
/// methods as safe no-ops without opening UDP sockets.</para>
/// </summary>
internal class NoopUdpNetServer : UNetServer {
  public override Dictionary<IPEndPoint, int> EndPoints { get; } = [];

  public override void SetIpAndPort(string ip, int port) {}

  public override void Start() {}

  public override UdpPacket[] ReadMessage() => null;

  public override void Dispose() {}

  public override int SendToClient(int clientId, Packet_UdpPacket packet) => 0;

  public override void Add(IPEndPoint endPoint, int clientId) {}

  public override void Remove(IServerPlayer player) {}

  public override void EnqueuePacket(UdpPacket udpPacket) {}
}
