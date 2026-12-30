using System;
using System.Reflection;

using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Base wrapper used to replace Vintage Story <c>internal</c>
/// <see cref="ServerSystem"/> implementations (such as
/// <c>ServerSystemLoadAndSaveGame</c>) that StoryTest cannot subclass directly
/// across assembly boundaries.</para>
///
/// <para>Required infrastructure for any fake wrapping an <c>internal</c>
/// <see cref="ServerSystem"/> (not instantiated directly by users).</para>
///
/// <para>Copies <c>FrameprofilerName</c> and the <see cref="ServerMain"/>
/// reference from <see cref="Real"/> and forwards every
/// <see cref="ServerSystem"/> lifecycle and tick method to <see cref="Real"/>,
/// so subclasses override only the narrow methods incompatible with unit
/// tests.</para>
/// </summary>
public class ForwardServerSystem : ServerSystem {
  public readonly ServerSystem Real;

  public static string GetFrameprofilerName(ServerSystem system) {
    FieldInfo fieldInfo =
        typeof(ServerSystem)
            .GetField("FrameprofilerName",
                      BindingFlags.Instance | BindingFlags.NonPublic);
    return (string)fieldInfo.GetValue(system);
  }

  public static void SetFrameprofilerName(ServerSystem system, string value) {
    FieldInfo fieldInfo =
        typeof(ServerSystem)
            .GetField("FrameprofilerName",
                      BindingFlags.Instance | BindingFlags.NonPublic);
    fieldInfo.SetValue(system, value);
  }

  public ForwardServerSystem(ServerSystem real) : base(ReadServerField(real)) {
    Real = real;
    SetFrameprofilerName(this, GetFrameprofilerName(real));
  }

  public override int GetUpdateInterval() { return Real.GetUpdateInterval(); }

  public override void OnServerTick(float dt) {
    Real.millisecondsSinceStart = millisecondsSinceStart;
    Real.OnServerTick(dt);
  }

  public override void OnSeparateThreadTick() {
    Real.millisecondsSinceStartSeperateThread =
        millisecondsSinceStartSeperateThread;
    Real.OnSeparateThreadTick();
  }

  [Obsolete("Use OnSeparateThreadTick() instead, dt is likely arbitrary here " +
            "and no longer used.")]
  public override void OnSeperateThreadTick(float dt) {
    Real.OnSeperateThreadTick(dt);
  }

  public override void OnRestart() { Real.OnRestart(); }

  public override void OnBeginInitialization() { Real.OnBeginInitialization(); }

  public override void OnBeginConfiguration() { Real.OnBeginConfiguration(); }

  public override void OnLoadAssets() { Real.OnLoadAssets(); }

  public override void OnFinalizeAssets() { Real.OnFinalizeAssets(); }

  public override void OnBeginModsAndConfigReady() {
    Real.OnBeginModsAndConfigReady();
  }

  public override void OnBeginGameReady(SaveGame savegame) {
    Real.OnBeginGameReady(savegame);
  }

  public override void OnBeginWorldReady() { Real.OnBeginWorldReady(); }

  public override void OnSeperateThreadShutDown() {
    Real.OnSeperateThreadShutDown();
  }

  public override void OnBeginRunGame() { Real.OnBeginRunGame(); }

  public override void OnBeginShutdown() { Real.OnBeginShutdown(); }

  public override void OnPlayerJoin(ServerPlayer player) {
    Real.OnPlayerJoin(player);
  }

  public override void OnPlayerSwitchGameMode(ServerPlayer player) {
    Real.OnPlayerSwitchGameMode(player);
  }

  public override void OnPlayerDisconnect(ServerPlayer player) {
    Real.OnPlayerDisconnect(player);
  }

  public override void OnServerPause() { Real.OnServerPause(); }

  public override void OnServerResume() { Real.OnServerResume(); }

  public override void OnPlayerJoinPost(ServerPlayer player) {
    Real.OnPlayerJoinPost(player);
  }

  public override void Dispose() { Real.Dispose(); }

  public ServerMain Server {
    get { return ReadServerField(Real); }
  }

  private static ServerMain ReadServerField(ServerSystem system) {
    FieldInfo serverField = system.GetType().GetField(
        "server", BindingFlags.Instance | BindingFlags.NonPublic);
    return (ServerMain)serverField.GetValue(system);
  }
}