using System;
using System.Reflection;

using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's <see cref="ServerSystemHeartbeat"/>.</para>
///
/// <para>Required: <see cref="TestServer"/> always installs this fake onto
/// <c>ServerMain.HeartbeatSystem</c> before <see cref="ServerMain.Launch"/> so
/// users cannot use the real <see cref="ServerSystemHeartbeat"/>. Because
/// <see cref="ServerMain"/> preserves a pre-assigned <c>HeartbeatSystem</c>
/// during launch, this is the earliest hook after <c>ServerMain.Systems</c> is
/// populated. Without it, <c>TestServer.OnBeginInitialization</c> never runs,
/// all 33 real systems stay active, and every <c>TestServer</c> unit test fails
/// when <c>ServerSystemLoadAndSaveGame</c> aborts launch on disk setup and
/// <c>Dispose()</c> times out for 10 seconds.</para>
///
/// <para>Exposes <see cref="BeginInitialization"/> and
/// <see cref="BeginRunGame"/> callbacks for <see cref="TestServer"/> and omits
/// <c>base.OnBeginRunGame()</c> so <see cref="ServerSystemHeartbeat"/> never
/// writes <c>serverconfig.json</c> to disk or attempts master-server
/// registration.</para>
/// </summary>
class FakeServerSystemHeartbeat(ServerMain server) : ServerSystemHeartbeat
(server) {
  public Action BeginInitialization = null;
  public Action BeginRunGame = null;

  public static FakeServerSystemHeartbeat Install(ServerMain server) {
    FakeServerSystemHeartbeat result = new(server);
    FieldInfo heartbeatSystemField = server.GetType().GetField(
        "HeartbeatSystem", BindingFlags.Instance | BindingFlags.NonPublic);
    heartbeatSystemField.SetValue(server, result);
    return result;
  }

  public override void OnBeginInitialization() {
    BeginInitialization?.Invoke();
    base.OnBeginInitialization();
  }

  public override void OnBeginRunGame() { BeginRunGame?.Invoke(); }
}
