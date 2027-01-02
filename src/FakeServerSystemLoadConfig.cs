using Newtonsoft.Json.Linq;

using Vintagestory.API.Datastructures;
using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's <see cref="ServerSystemLoadConfig"/>.</para>
///
/// <para>Required: <see cref="TestServer"/> always substitutes this fake in
/// <c>MaybeReplaceServerSystem</c> so users cannot run the real
/// <see cref="ServerSystemLoadConfig"/> (and denying it leaves
/// <c>ServerMain.Config</c> uninitialized, crashing startup). Running with the
/// real system reads and writes <c>serverconfig.json</c> under
/// <c>GamePaths.Config</c> during <see cref="OnBeginConfiguration"/> and
/// <see cref="OnServerTick"/>, leaking configuration across runs.</para>
///
/// <para>Generates default server configuration and player roles strictly in
/// memory during <see cref="OnBeginConfiguration"/> and clears
/// <c>ConfigNeedsSaving</c> during <see cref="OnServerTick"/> without writing
/// any files to disk.</para>
/// </summary>
public class FakeServerSystemLoadConfig(ServerMain server)
    : ServerSystemLoadConfig
(server) {
  private readonly ServerMain _server = server;

  public override void OnBeginConfiguration() {
    GenerateConfig(_server);
    _server.Config.WorldConfig.WorldConfiguration ??=
        new JsonObject(new JObject());
    if (_server.Config.Roles == null || _server.Config.Roles.Count == 0) {
      _server.Config.InitializeRoles();
    }
    SetRuntimeAntiAbuseLevel(_server);
    _server.Config.onPasswordChanged += SetRuntimeAntiAbuseLevel;
    _server.Config.onWhitelistmodeChanged += SetRuntimeAntiAbuseLevel;
    _server.Config.onAntiAbuseChanged += SetRuntimeAntiAbuseLevel;
  }

  private void SetRuntimeAntiAbuseLevel() { SetRuntimeAntiAbuseLevel(_server); }

  public override void OnServerTick(float dt) {
    _server.ConfigNeedsSaving = false;
  }
}
