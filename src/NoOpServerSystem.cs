using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces any disallowed <see cref="ServerSystem"/> entry in the
/// original <c>ServerMain.Systems</c> array during
/// <c>TestServer.OnBeginInitialization</c>.</para>
///
/// <para>Required whenever a test denies any <see cref="ServerSystem"/>
/// positioned after <c>HeartbeatSystem</c> (such as <c>ServerUdpNetwork</c>).
/// Users cannot disable this stub when denying systems because
/// <c>ServerMain.EnterRunPhase(EnumServerRunPhase.Initialization)</c> caches
/// the <c>Systems</c> array before iterating; without this stub, denying
/// <c>ServerSystemEntitySimulation</c> fails startup in
/// <c>ServerUdpNetwork.OnBeginInitialization</c> via
/// <c>PhysicsManager.Init</c> with <c>InvalidOperationException</c>.</para>
///
/// <para>Provides an empty <see cref="ServerSystem"/> whose lifecycle and tick
/// hooks do nothing.</para>
/// </summary>
class NoOpServerSystem(ServerMain server) : ServerSystem
(server);