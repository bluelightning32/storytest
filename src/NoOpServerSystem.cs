using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Placeholder <see cref="ServerSystem"/> that
/// <c>TestServer.OnBeginInitialization</c> installs in place of disallowed
/// entries in the original <c>ServerMain.Systems</c> and
/// <c>ChunkServerThread.serversystems</c> arrays.</para>
///
/// <para>Required whenever a test denies any <see cref="ServerSystem"/>
/// positioned after <c>HeartbeatSystem</c> (such as <c>ServerUdpNetwork</c> in
/// <see cref="ServerOptions.AssetsOnly"/>) or running on
/// <c>ChunkServerThread</c>. Users cannot disable this stub when denying
/// systems because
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
