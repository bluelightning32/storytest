using System.Collections.Generic;

using Vintagestory.Common;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's UDP client (<c>UdpNetClient</c>,
/// <see cref="UNetClient"/>) on <c>ClientMain.UdpNetClient</c>.</para>
///
/// <para>Required by <c>TestClient</c> when <c>NetworkAPI</c> sends player
/// position packets (for example, during
/// <c>SystemMouseInWorldInteractions.TryBeginUseBlock</c>).</para>
///
/// <para>Accepts and discards outgoing UDP packets without opening sockets, and
/// reports no incoming UDP messages.</para>
/// </summary>
internal class NoopUdpNetClient : UNetClient {
#pragma warning disable CS0067
  public override event UdpConnectionRequest DidReceiveUdpConnectionRequest;
#pragma warning restore CS0067

  public override void Connect(string ip, int port) {}

  public override IEnumerable<Packet_UdpPacket> ReadMessage() => null;

  public override void Send(Packet_UdpPacket udpPacket) {}

  public override void EnqueuePacket(Packet_UdpPacket udpPacket) {}
}
