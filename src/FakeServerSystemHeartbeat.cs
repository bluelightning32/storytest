using System;
using System.Reflection;

using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// ServerSystemHeartbeat is one of the few systems that can be installed on
/// ServerMain before the Launch method. It provides a convenient hook to run
/// arbitrary code early in the launch sequence.
/// </summary>
class FakeServerSystemHeartbeat(ServerMain server) : ServerSystemHeartbeat
(server) {
  public Action BeginInitialization = null;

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
}