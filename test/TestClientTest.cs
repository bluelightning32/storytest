using Delightful.StoryTest.Extensions;

using Vintagestory.API.Config;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Test;

[TestClass]
public class TestClientTest {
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
