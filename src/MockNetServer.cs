using System.Collections.Concurrent;

using Vintagestory.Common;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's <c>TcpNetServer</c> /
/// <c>DummyTcpNetServer</c> as a <see cref="NetServer"/> in
/// <c>ServerMain.MainSockets[0]</c>.</para>
///
/// <para>Optional: <see cref="TestServer"/> installs an instance on
/// <c>MainSockets[0]</c> so any <see cref="MockNetConnection"/> passed to
/// <see cref="TestServer.ConnectPlayer"/> can enqueue incoming client packets
/// without opening a socket. Tests using only offline players never enqueue
/// messages to it.</para>
///
/// <para>Buffers <see cref="NetIncomingMessage"/> instances in a thread-safe
/// queue drained by <c>ServerMain.PacketParsingLoop()</c> during
/// <see cref="TestServer.StepTicks"/>.</para>
/// </summary>
internal class MockNetServer : NetServer {
  private readonly ConcurrentQueue<NetIncomingMessage> _incoming = new();

  public override string LocalEndpoint => "mock://loopback";

  public override void SetIpAndPort(string ip, int port) {}

  public override void Start() {}

  internal void Enqueue(NetIncomingMessage message) {
    _incoming.Enqueue(message);
  }

  public override NetIncomingMessage ReadMessage() {
    return _incoming.TryDequeue(out NetIncomingMessage message) ? message
                                                                : null;
  }

  public override void Dispose() { _incoming.Clear(); }
}
