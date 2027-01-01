using Delightful.StoryTest.Extensions;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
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

  [TestMethod]
  public void
  TesselatesVanillaBlockShapesAndInsertsColorBurnTextureOnAssetsOnlyServer() {
    ServerOptions serverOptions = ServerOptions.AssetsOnly();
    serverOptions.AllowedBlockFiles = ["rock.json", "chest.json"];
    using TestServer server = new(serverOptions);

    // Assets-only server: TestClient decodes Packet_ServerAssets, block
    // shapes, and texture atlases via real HandleServerAssets_Initial().
    using TestClient client = new(server);

    // 1. Tessellate a standard cube block (rock-granite) and check its atlas
    //    position and UVs.
    Block granite =
        client.World.GetBlock(new AssetLocation("game:rock-granite"));
    Assert.IsNotNull(granite);
    client.Api.Tesselator.TesselateBlock(granite, out MeshData graniteMesh);
    Assert.IsNotNull(graniteMesh);
    Assert.IsGreaterThan(0, graniteMesh.VerticesCount);
    Assert.IsGreaterThan(0, graniteMesh.IndicesCount);
    Assert.IsTrue(graniteMesh.TextureIds.Length > 0 &&
                  graniteMesh.TextureIds[0] > 0);

    TextureAtlasPosition granitePos =
        client.Api.BlockTextureAtlas.GetPosition(granite, "up");
    Assert.IsNotNull(granitePos);
    Assert.IsGreaterThan(0, granitePos.atlasTextureId);
    Assert.IsGreaterThan(granitePos.x1, granitePos.x2);
    Assert.IsGreaterThan(granitePos.y1, granitePos.y2);

    // 2. Tessellate a multi-element shaped block (chest-east) both via
    //    TesselateBlock and directly via TesselateShape with its loaded Shape.
    Block chest = client.World.GetBlock(new AssetLocation("game:chest-east"));
    Assert.IsNotNull(chest);
    client.Api.Tesselator.TesselateBlock(chest, out MeshData chestMesh);
    Assert.IsNotNull(chestMesh);
    Assert.IsGreaterThan(graniteMesh.VerticesCount, chestMesh.VerticesCount);

    Shape chestShape =
        client.Api.TesselatorManager.GetCachedShape(chest.Shape.Base);
    Assert.IsNotNull(chestShape);
    client.Api.Tesselator.TesselateShape(chest, chestShape,
                                         out MeshData directShapeMesh);
    Assert.IsNotNull(directShapeMesh);
    Assert.IsGreaterThan(0, directShapeMesh.VerticesCount);
    for (int i = 0; i < directShapeMesh.UvCount; i++) {
      Assert.IsTrue(directShapeMesh.Uv[i] is >= 0f and <= 1f,
                    $"UV[{i}] out of range: {directShapeMesh.Uv[i]}");
    }

    // 3. Bake a runtime ColorBurn blended texture via GetOrInsertTexture
    //    synchronously on the test thread and confirm SkiaSharp decoded and
    //    blended real pixels (different average color from the base texture).
    CompositeTexture baseTex = granite.Textures["up"];
    int baseAvgColor = client.Api.BlockTextureAtlas.GetAverageColor(
        baseTex.Baked.TextureSubId);

    CompositeTexture tinted = baseTex.Clone();
    tinted.BlendedOverlays = [new BlendedOverlayTexture {
      Base = new AssetLocation("game:block/stone/rock/basalt1"),
      BlendMode = EnumColorBlendMode.ColorBurn
    }];
    bool inserted = client.Api.BlockTextureAtlas.GetOrInsertTexture(
        tinted, out int tintedSubId, out TextureAtlasPosition tintedPos);
    Assert.IsTrue(inserted);
    Assert.AreNotEqual(baseTex.Baked.TextureSubId, tintedSubId);
    Assert.IsNotNull(tintedPos);
    Assert.IsGreaterThan(0, tintedPos.atlasTextureId);
    Assert.IsGreaterThan(tintedPos.x1, tintedPos.x2);
    Assert.IsGreaterThan(tintedPos.y1, tintedPos.y2);

    int tintedAvgColor =
        client.Api.BlockTextureAtlas.GetAverageColor(tintedSubId);
    Assert.AreNotEqual(baseAvgColor, tintedAvgColor,
                       "Expected ColorBurn overlay to change decoded pixels.");

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void RunMainTasksUntilDrainsQueuedCallbacksAndTimesOut() {
    ServerOptions serverOptions = ServerOptions.AssetsOnly();
    serverOptions.AllowedBlockFiles = ["rock.json"];
    serverOptions.AllowedItemFiles = [];
    using TestServer server = new(serverOptions);
    using TestClient client = new(server);

    Assert.IsTrue(client.RunMainTasksUntil(0, () => true));
    Assert.IsFalse(client.RunMainTasksUntil(10, () => false));

    bool ran = false;
    _ = Task.Run(() => {
      client.Api.Event.EnqueueMainThreadTask(() => ran = true, "test-task");
    });
    Assert.IsTrue(client.RunMainTasksUntil(5000, () => ran));
    AssertNoErrors(server, client);
  }

  private static void AssertNoErrors(TestServer server, TestClient client) {
    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected server errors:\n" +
                       server.Logger.FormatCapturedLogs());
    Assert.IsEmpty(client.Logger.Errors,
                   "Unexpected client errors:\n" +
                       client.Logger.FormatCapturedLogs());
  }
}
