using Delightful.StoryTest.Extensions;

using Vintagestory.API.Config;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace Delightful.StoryTest.Test;

[TestClass]
public class TestClientTest {
  [TestMethod]
  public void
  BootsAgainstAssetsOnlyServerLoadsClientModsAndRespectsSystemFiltering() {
    using TestServer server = new(ServerOptions.AssetsOnly());
    using (TestClient client = new(server)) {
      Assert.IsNotNull(client.Client);
      Assert.IsNotNull(client.Api);
      Assert.IsNotNull(client.World);
      Assert.IsNotNull(client.Logger);
      Assert.IsInstanceOfType<FakeClientSystemModHandler>(
          client.Client.modHandler);
      Assert.IsTrue(client.Api.ModLoader.IsModEnabled("survival"));
      Assert.IsNotNull(client.Api.ModLoader.GetModSystem<SurvivalCoreSystem>());
      Assert.IsEmpty(client.Client.ClientThreads);

      Assert.IsTrue(client.Systems.Any(s => s is SystemNetworkProcess));
      Assert.IsTrue(client.Systems.Any(s => s is SystemRenderEntities));
      Assert.IsFalse(client.Systems.Any(s => s is SystemMusicEngine));
      Assert.IsFalse(client.Systems.Any(s => s is SystemPlayerControl));
      Assert.IsFalse(client.Systems.Any(s => s is SystemRenderTerrain));
      Assert.IsFalse(client.Systems.Any(s => s is SystemRenderDecals));
      Assert.IsFalse(client.Systems.Any(s => s is SystemVideoRecorder));
      Assert.IsFalse(client.Systems.Any(s => s is SystemCinematicCamera));

      Assert.IsEmpty(server.Logger.Errors,
                     "Unexpected server errors:\n" +
                         server.Logger.FormatCapturedLogs());
      Assert.IsEmpty(client.Logger.Errors,
                     "Unexpected client errors:\n" +
                         client.Logger.FormatCapturedLogs());
    }

    ClientOptions customOptions = new();
    customOptions.DenySystems.Add(typeof(SystemRenderEntities));
    customOptions.AllowSystems.Add(typeof(SystemPlayerControl));
    using TestClient filtered = new(server, customOptions);
    Assert.IsFalse(filtered.Systems.Any(s => s is SystemRenderEntities));
    Assert.IsTrue(filtered.Systems.Any(s => s is SystemPlayerControl));
    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected server errors:\n" +
                       server.Logger.FormatCapturedLogs());
    Assert.IsEmpty(filtered.Logger.Errors,
                   "Unexpected client errors:\n" +
                       filtered.Logger.FormatCapturedLogs());
  }

  [TestMethod]
  public void RejectsOverlappingClientsDisposedServerAndInvalidOptions() {
    TestServer server = new(ServerOptions.AssetsOnly());
    TestClient first = new(server);
    try {
      Assert.IsNotNull(first.Client);
      Assert.IsNotNull(first.Api);
      Assert.IsNotNull(first.World);
      Assert.IsNotNull(first.Logger);
      Assert.IsNotEmpty(first.Systems);
      Assert.IsEmpty(first.Client.ClientThreads);

      Assert.ThrowsExactly<InvalidOperationException>(
          () => new TestClient(server));
      Assert.IsTrue(first.Api.ModLoader.IsModEnabled("survival"));
      Assert.IsTrue(first.Client.Platform.IsFocused);
      Assert.IsNotNull(first.Client.api);
      Assert.IsEmpty(first.Logger.Errors,
                     "Unexpected client errors:\n" +
                         first.Logger.FormatCapturedLogs());

      Assert.ThrowsExactly<ArgumentOutOfRangeException>(
          () => new TestClient(server, new ClientOptions { WindowWidth = 0 }));
    } finally {
      first.Dispose();
      server.Dispose();
    }

    Assert.ThrowsExactly<ObjectDisposedException>(() => new TestClient(server));
  }

  [TestMethod]
  public void RepeatedClientCreationAndDisposalResetGlobalsCleanly() {
    using TestServer server = new(ServerOptions.AssetsOnly());

    using (TestClient first =
               new(server, new ClientOptions { GuiScale = 1.5f })) {
      Assert.AreEqual(1.5f, ClientSettings.GUIScale);
      Assert.AreEqual(1.5f, RuntimeEnv.GUIScale);
      Assert.IsEmpty(first.Logger.Errors,
                     "Unexpected client errors:\n" +
                         first.Logger.FormatCapturedLogs());
    }

    Assert.AreEqual(1f, RuntimeEnv.GUIScale);
    Assert.AreEqual(0, RuntimeEnv.MainThreadId);
    Assert.IsNotNull(ScreenManager.Platform);
    Assert.IsTrue(ScreenManager.Platform.IsShuttingDown);
    Assert.IsNull(ClientSystemStartup.instance);

    using (TestClient second = new(server)) {
      Assert.AreEqual(1f, ClientSettings.GUIScale);
      Assert.AreEqual(1f, RuntimeEnv.GUIScale);
      Assert.IsEmpty(second.Logger.Errors,
                     "Unexpected client errors:\n" +
                         second.Logger.FormatCapturedLogs());
    }

    Assert.AreEqual(1f, RuntimeEnv.GUIScale);
    Assert.AreEqual(0, RuntimeEnv.MainThreadId);
    Assert.IsNotNull(ScreenManager.Platform);
    Assert.IsTrue(ScreenManager.Platform.IsShuttingDown);
    Assert.IsNull(ClientSystemStartup.instance);
    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected server errors:\n" +
                       server.Logger.FormatCapturedLogs());
  }
}
