using System;
using System.Collections.Concurrent;

using Vintagestory.Common;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's <c>TcpNetClient</c> /
/// <c>DummyTcpNetClient</c> as a <see cref="NetClient"/> on
/// <c>ClientMain.MainNetClient</c>.</para>
///
/// <para>Required by <c>TestClient</c>: pairs with a server-side
/// <see cref="MockNetConnection"/> so client and server exchange real
/// serialized packets completely in memory with no sockets.</para>
///
/// <para>Buffers incoming decompressed server packet frames in a thread-safe
/// queue read by <c>SystemNetworkProcess.OnSeperateThreadGameTick</c> and
/// forwards outgoing client packet bytes to
/// <see cref="MockNetConnection.SendRawToServer"/>.</para>
/// </summary>
internal class MockNetClient : NetClient {
  private readonly ConcurrentQueue<NetIncomingMessage> _incoming = new();
  private readonly MockNetConnection _connection;

  public MockNetClient(MockNetConnection connection) {
    ArgumentNullException.ThrowIfNull(connection);
    _connection = connection;
    _connection.RawPacketReceived += EnqueuePacketFromServer;
  }

  public override int CurrentlyReceivingBytes => 0;

  public override void Connect(string ip, int port,
                               Action<ConnectionResult> onConnectionResult,
                               Action<Exception> onDisconnected) {
    onConnectionResult?.Invoke(new ConnectionResult { connected = true });
  }

  private void EnqueuePacketFromServer(byte[] payload) {
    _incoming.Enqueue(new NetIncomingMessage {
      Type = NetworkMessageType.Data, message = payload,
      messageLength = payload.Length, originalMessageLength = payload.Length
    });
  }

  public override NetIncomingMessage ReadMessage() {
    return _incoming.TryDequeue(out NetIncomingMessage message) ? message
                                                                : null;
  }

  public override void Send(byte[] data) {
    if (data == null || data.Length == 0) {
      return;
    }
    _connection.SendRawToServer(data);
  }

  public override void Dispose() {
    _connection.RawPacketReceived -= EnqueuePacketFromServer;
    _incoming.Clear();
  }
}
