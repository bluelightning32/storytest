using System.Collections.Immutable;
using System.Diagnostics;
using System.Drawing;

using Delightful.StoryTest.Extensions;

using SkiaSharp;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace Delightful.StoryTest.Test;

[TestClass]
public class TestClientTest {
  [TestMethod]
  public void BootsOnAssetsOnlyServerLoadsModsAndFiltersSystems() {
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
    }

    try {
      Assert.ThrowsExactly<InvalidOperationException>(
          () => new TestClient(server,
                               new ClientOptions { ConnectPlayer = true }));
    } finally {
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
  public void TesselatesBlockShapesAndInsertsColorBurnTexture() {
    ServerOptions serverOptions = ServerOptions.AssetsOnly();
    serverOptions.AllowedBlockFiles = ["rock.json", "chest.json"];
    using TestServer server = new(serverOptions);

    // Assets-only server: TestClient decodes Packet_ServerAssets, block
    // shapes, and texture atlases via real HandleServerAssets_Initial().
    using TestClient client = new(server);
    Assert.IsNull(client.ServerPlayer);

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

  [TestMethod]
  public void RepeatedClientCreationAndDisposalLeaveServerIntact() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);
    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    for (int i = 0; i < 2; i++) {
      using TestClient client =
          new(server,
              new ClientOptions { PlayerName = $"player{i}",
                                  PlayerUid = $"uid-player-{i}",
                                  SpawnPosition = new Vec3d(4.5, 2.0, 4.5) });
      Assert.IsNotNull(client.ServerPlayer);
      Assert.IsTrue(client.Client.Spawned);
      Block clientGranite =
          client.World.GetBlock(new AssetLocation("game:rock-granite"));
      client.Api.Tesselator.TesselateBlock(clientGranite, out MeshData mesh);
      Assert.IsGreaterThan(0, mesh.VerticesCount);
      AssertNoErrors(server, client);
    }

    Assert.IsEmpty(server.Server.Clients);
    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Assert.IsNotNull(granite);
    server.World.BlockAccessor.SetBlock(granite.Id, new BlockPos(2, 2, 2));
    Assert.AreEqual(granite.Id, server.World.BlockAccessor.GetBlockId(
                                    new BlockPos(2, 2, 2)));
    Assert.IsEmpty(server.Logger.Errors,
                   "Unexpected server errors:\n" +
                       server.Logger.FormatCapturedLogs());
  }

  [TestMethod]
  public void ConnectedClientSyncsBlocksTriggersHotKeyAndRightClicksChest() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json", "chest.json"];
    using TestServer server = new(options);

    // Build a 3-block granite platform at y = 1 and place a chest at (6, 2, 4).
    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");

    Block chest = server.World.GetBlock(new AssetLocation("game:chest-east"));
    Assert.IsNotNull(chest);
    BlockPos chestPos = new(6, 2, 4);
    server.World.BlockAccessor.SetBlock(chest.Id, chestPos);
    Assert.IsInstanceOfType<BlockEntityGenericTypedContainer>(
        server.World.BlockAccessor.GetBlockEntity(chestPos));

    ClientOptions clientOptions =
        new() { PlayerName = "tester", PlayerUid = "uid-tester",
                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) };
    using TestClient client = new(server, clientOptions);

    GuiDialog openedInventory = null;
    GuiDialog closedInventory = null;
    GuiDialogBlockEntityInventory openedChestDialog = null;
    client.DialogOpened += dialog => {
      if (dialog is GuiDialogInventory) {
        openedInventory = dialog;
      } else if (dialog is GuiDialogBlockEntityInventory invDialog) {
        openedChestDialog = invDialog;
      }
    };
    client.DialogClosed += dialog => {
      if (dialog is GuiDialogInventory) {
        closedInventory = dialog;
      }
    };

    GuiDialogInventory inventoryDialog =
        client.FindDialog<GuiDialogInventory>();
    Assert.IsNotNull(inventoryDialog);
    Assert.IsTrue(client.TriggerHotKey("inventorydialog"));
    Assert.IsTrue(inventoryDialog.IsOpened());
    Assert.AreSame(inventoryDialog, openedInventory);
    Assert.IsTrue(client.TriggerHotKey("inventorydialog"));
    Assert.IsFalse(inventoryDialog.IsOpened());
    Assert.AreSame(inventoryDialog, closedInventory);

    // Let chunks and the chest block entity sync to the client naturally.
    client.SyncWithServer(5);
    Assert.AreEqual(chest.Code,
                    client.World.BlockAccessor.GetBlock(chestPos).Code);
    Assert.IsInstanceOfType<BlockEntityGenericTypedContainer>(
        client.World.BlockAccessor.GetBlockEntity(chestPos));

    client.RightClick(new BlockSelection(chestPos, BlockFacing.WEST, chest));
    Assert.IsTrue(client.StepUntil(() => openedChestDialog != null),
                  "Expected right-clicking the chest to open " +
                      "GuiDialogBlockEntityInventory.\n" + "Server errors:\n" +
                      server.Logger.FormatCapturedLogs() +
                      "\nClient errors:\n" +
                      client.Logger.FormatCapturedLogs());
    Assert.IsTrue(openedChestDialog.IsOpened());
    Assert.AreEqual(16, openedChestDialog.Inventory.Count);
    Assert.AreEqual(EnumHandInteract.None,
                    client.ServerPlayer.Entity.Controls.HandUse);

    // Verify TestClient.StepUntil itself (stepServer: false and returning false
    // when maxSteps is exhausted), unrelated to the chest dialog above.
    long clientMsBefore = client.Client.InWorldEllapsedMs;
    long serverMsBefore = server.World.ElapsedMilliseconds;
    Assert.IsTrue(client.StepUntil(
        () => client.Client.InWorldEllapsedMs >= clientMsBefore + 100,
        maxSteps: 5, stepMillis: 50, stepServer: false));
    Assert.AreEqual(clientMsBefore + 100, client.Client.InWorldEllapsedMs);
    Assert.AreEqual(serverMsBefore, server.World.ElapsedMilliseconds);
    Assert.IsFalse(
        client.StepUntil(() => false, maxSteps: 2, stepServer: false));
    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void ConnectPlayerFalseAndUnskippedCharacterCreation() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    using TestServer server = new(options);
    server.SetChunkDBThreadPaused(true);
    server.Api.WorldManager.LoadChunkColumnPriority(0, 0);
    server.LoadChunksInline();

    using (TestClient assetsOnly =
               new(server, new ClientOptions { ConnectPlayer = false })) {
      Assert.IsNull(assetsOnly.ServerPlayer);
      Assert.IsNotNull(
          assetsOnly.World.GetBlock(new AssetLocation("game:rock-granite")));
      AssertNoErrors(server, assetsOnly);
    }

    using TestClient unskipped = new(server, new ClientOptions {
      PlayerName = "newplayer", PlayerUid = "uid-newplayer",
      SpawnPosition = new Vec3d(4.5, 2.0, 4.5), SkipCharacterCreation = false
    });
    Assert.IsNotNull(unskipped.ServerPlayer);
    Assert.IsTrue(unskipped.Client.Spawned);
    GuiDialogCreateCharacter createDialog =
        unskipped.Api.Gui.OpenedGuis.OfType<GuiDialogCreateCharacter>()
            .SingleOrDefault();
    Assert.IsNotNull(createDialog);
    Assert.IsTrue(createDialog.IsOpened());
    string pngPath = RenderedDialogPath("create-character.png");
    using RenderedDialog rendered =
        unskipped.RenderDialogToPng(createDialog, pngPath);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(300, rendered.Width);
    Assert.IsGreaterThan(300, rendered.Height);
    AssertTightlyCropped(rendered);
    // Whole dialog typically has ~9,000-9,400 distinct colors on Linux and
    // ~3,200 on Windows (Cairo's font anti-aliasing differs across platforms).
    Assert.IsGreaterThan(2000, rendered.CountDistinctColors());

    // Check the 3D Seraph preview inset directly: the empty inset has only
    // ~30 dark-brown shades vs ~460+ colors when the randomized Seraph renders.
    HashSet<RgbaColor> previewColors = [];
    for (int y = 75; y <= 505; y++) {
      for (int x = 248; x <= 495; x++) {
        previewColors.Add(rendered.GetPixel(x, y));
      }
    }
    Assert.IsGreaterThan(150, previewColors.Count);
    AssertNoErrors(server, unskipped);
  }

  [TestMethod]
  public void HoldingRightClickEatsFoodIncreasesSaturationAndNutrition() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    options.AllowedItemFiles = ["bread.json", "rot.json"];
    using TestServer server = new(options);

    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");
    Item bread =
        server.World.GetItem(new AssetLocation("game:bread-spelt-perfect"));
    Assert.IsNotNull(bread);

    using TestClient client =
        new(server,
            new ClientOptions { PlayerName = "eater", PlayerUid = "uid-eater",
                                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) });

    ItemSlot activeSlot =
        client.ServerPlayer.InventoryManager.GetHotbarInventory()[0];
    activeSlot.Itemstack = new ItemStack(bread, 2);
    activeSlot.MarkDirty();

    EntityBehaviorHunger serverHunger =
        client.ServerPlayer.Entity.GetBehavior<EntityBehaviorHunger>();
    Assert.IsNotNull(serverHunger);
    serverHunger.Saturation = 500f;
    serverHunger.GrainLevel = 0f;

    client.SyncWithServer(3);
    float satBefore = serverHunger.Saturation;
    float grainBefore = serverHunger.GrainLevel;

    // Holding briefly (below tryEatStop's 0.95 s threshold) cancels without
    // consuming the bread or increasing nutrition.
    client.RightClick(holdMillis: 200);
    client.SyncWithServer(2);
    Assert.AreEqual(2, activeSlot.StackSize);
    Assert.AreEqual(grainBefore, serverHunger.GrainLevel);
    Assert.IsLessThanOrEqualTo(satBefore, serverHunger.Saturation);
    Assert.AreEqual(EnumHandInteract.None,
                    client.ServerPlayer.Entity.Controls.HandUse);

    // Holding past 1.0 s completes eating (bread-spelt-perfect grants 300
    // satiety in the Grain category).
    float satBeforeEat = serverHunger.Saturation;
    client.RightClick(holdMillis: 1200);
    client.SyncWithServer(2);
    Assert.AreEqual(1, activeSlot.StackSize);
    Assert.IsGreaterThan(satBeforeEat + 200f, serverHunger.Saturation);
    Assert.IsGreaterThan(grainBefore, serverHunger.GrainLevel);
    Assert.AreEqual(EnumHandInteract.None,
                    client.ServerPlayer.Entity.Controls.HandUse);
    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void CrouchRightClickingStrawDummyEntityPicksItUp() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    options.AllowedItemFiles = ["strawdummy.json"];
    options.OtherAllowedAssetFiles[AssetCategory.entities] =
        ["strawdummy.json"];
    options.OtherAllowedAssetFiles[AssetCategory.shapes] = ["strawdummy.json"];
    using TestServer server = new(options);

    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");
    EntityProperties dummyProps =
        server.World.GetEntityType(new AssetLocation("game:strawdummy"));
    Assert.IsNotNull(dummyProps);
    Entity serverDummy = server.World.ClassRegistry.CreateEntity(dummyProps);
    serverDummy.Pos.SetPos(5.5, 2.0, 4.5);
    server.World.SpawnEntity(serverDummy);

    int serverInteractCount = 0;
    long lastEntityId = 0;
    string lastPlayerUid = null;
    int lastMode = -1;
    server.Api.Event.OnPlayerInteractEntity +=
        (Entity entity, IPlayer byPlayer, ItemSlot slot, Vec3d hitPosition,
         int mode, ref EnumHandling handling) => {
          serverInteractCount++;
          lastEntityId = entity.EntityId;
          lastPlayerUid = byPlayer.PlayerUID;
          lastMode = mode;
        };

    using TestClient client = new(
        server, new ClientOptions { PlayerName = "dummyuser",
                                    PlayerUid = "uid-dummyuser",
                                    SpawnPosition = new Vec3d(4.5, 2.0, 4.5) });
    client.SyncWithServer(5);

    Entity clientDummy = client.World.GetEntityById(serverDummy.EntityId);
    Assert.IsNotNull(clientDummy);
    Assert.IsTrue(serverDummy.Alive);
    Assert.IsTrue(clientDummy.Alive);

    EntitySelection dummySel =
        new() { Entity = clientDummy, Position = clientDummy.Pos.XYZ.Clone(),
                HitPosition = new Vec3d(0.0, 1.0, 0.0),
                Face = BlockFacing.WEST };
    ItemSlot serverSlot0 =
        client.ServerPlayer.InventoryManager.GetHotbarInventory()[0];
    ItemSlot clientSlot0 =
        client.World.Player.InventoryManager.GetHotbarInventory()[0];

    // Plain right-click reaches the server entity-interaction handler, but
    // EntityStrawDummy.OnInteract leaves the dummy in place without ShiftKey.
    client.RightClick(dummySel);
    client.SyncWithServer(3);
    Assert.AreEqual(1, serverInteractCount);
    Assert.AreEqual(serverDummy.EntityId, lastEntityId);
    Assert.AreEqual("uid-dummyuser", lastPlayerUid);
    Assert.AreEqual((int)EnumInteractMode.Interact, lastMode);
    Assert.IsTrue(serverDummy.Alive);
    Assert.IsTrue(serverSlot0.Empty);

    // Crouch right-click picks up the straw dummy into the hotbar and calls
    // Die() on the server entity.
    // ClientSystemEntities.HandleEntityDespawnPacket defers entity removal onto
    // MainThreadTasks, so step until the despawn completes on the client.
    client.RightClick(dummySel, shiftKey: true);
    Assert.IsTrue(client.StepUntil(() => client.World.GetEntityById(
                                             serverDummy.EntityId) == null),
                  "Expected straw dummy to despawn on the client.");
    Assert.AreEqual(2, serverInteractCount);
    Assert.AreEqual(serverDummy.EntityId, lastEntityId);
    Assert.AreEqual("uid-dummyuser", lastPlayerUid);
    Assert.AreEqual((int)EnumInteractMode.Interact, lastMode);
    // Entity.Die() despawns the straw dummy on the server, and
    // ClientSystemEntities.HandleEntityDespawnPacket removes it from
    // LoadedEntities without updating Alive on the detached client instance.
    Assert.IsFalse(serverDummy.Alive);
    Assert.IsNull(client.World.GetEntityById(serverDummy.EntityId));
    Assert.IsFalse(client.ServerPlayer.Entity.Controls.ShiftKey);
    Assert.IsFalse(serverSlot0.Empty);
    Assert.AreEqual(1, serverSlot0.StackSize);
    Assert.AreEqual(new AssetLocation("game:strawdummy"),
                    serverSlot0.Itemstack.Collectible.Code);
    Assert.IsFalse(clientSlot0.Empty);
    Assert.AreEqual(new AssetLocation("game:strawdummy"),
                    clientSlot0.Itemstack.Collectible.Code);
    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void RightClickingChestOpensAndRendersInventoryDialog() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json", "chest.json"];
    using TestServer server = new(options);

    // Build a 3-block granite platform at y = 1 and place a chest at (6, 2, 4).
    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");

    Block chest = server.World.GetBlock(new AssetLocation("game:chest-east"));
    Assert.IsNotNull(chest);
    BlockPos chestPos = new(6, 2, 4);
    server.World.BlockAccessor.SetBlock(chest.Id, chestPos);
    Assert.IsInstanceOfType<BlockEntityGenericTypedContainer>(
        server.World.BlockAccessor.GetBlockEntity(chestPos));

    ClientOptions clientOptions =
        new() { PlayerName = "tester", PlayerUid = "uid-tester",
                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) };
    using TestClient client = new(server, clientOptions);

    string pngPath = RenderedDialogPath("chest-inventory.png");
    GuiDialogBlockEntityInventory openedDialog = null;
    client.DialogOpened += dialog => {
      if (dialog is GuiDialogBlockEntityInventory invDialog) {
        openedDialog = invDialog;
      }
    };

    // Let chunks and the chest block entity sync to the client naturally.
    client.SyncWithServer(5);
    Assert.AreEqual(chest.Code,
                    client.World.BlockAccessor.GetBlock(chestPos).Code);
    Assert.IsInstanceOfType<BlockEntityGenericTypedContainer>(
        client.World.BlockAccessor.GetBlockEntity(chestPos));

    client.RightClick(new BlockSelection(chestPos, BlockFacing.WEST, chest));
    Assert.IsTrue(client.StepUntil(() => openedDialog != null),
                  "Expected right-clicking the chest to open " +
                      "GuiDialogBlockEntityInventory.\n" + "Server errors:\n" +
                      server.Logger.FormatCapturedLogs() +
                      "\nClient errors:\n" +
                      client.Logger.FormatCapturedLogs());
    Assert.IsTrue(openedDialog.IsOpened());
    Assert.AreEqual(16, openedDialog.Inventory.Count);

    using RenderedDialog rendered =
        client.RenderDialogToPng(openedDialog, pngPath);
    Assert.IsNotNull(rendered);

    // Verify saved PNG file and pixel-inspection helpers.
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(150, rendered.Width);
    Assert.IsGreaterThan(150, rendered.Height);
    AssertTightlyCropped(rendered);
    Assert.IsGreaterThan(20, rendered.CountDistinctColors());
    ImmutableList<RgbaColor> colors = rendered.GetMostCommonColors();
    Assert.AreEqual(rendered.CountDistinctColors(), colors.Count);
    // The two most common colors come from the 16 empty inventory slots:
    // GuiElementItemSlotGridBase fills each slot with
    // GuiStyle.DialogSlotBackColor (RGBA 255, 226, 194, 255), strokes the
    // border with DialogSlotFrontColor, and runs BlurFull(4) twice, leaving:
    //   [0] RGBA(253, 224, 192, 255) — bright cream center of each slot
    //   [1] RGBA(252, 223, 191, 255) — 1-px inner gradient ring around it
    Assert.AreEqual(new RgbaColor(253, 224, 192, 255), colors[0]);
    Assert.AreEqual(new RgbaColor(252, 223, 191, 255), colors[1]);
    RgbaColor center =
        rendered.GetPixel(rendered.Width / 2, rendered.Height / 2);
    Assert.IsGreaterThan((byte)0, center.A);

    rendered.Dispose();
    Assert.ThrowsExactly<ObjectDisposedException>(() => _ = rendered.Width);

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void OpeningCharacterDialogRendersCharacterAndClothingTabToPng() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    options.AllowedItemFiles = [
      "upperbody.json", "upperbodyover.json", "lowerbody.json", "foot.json",
      "hand.json"
    ];
    using TestServer server = new(options);

    server.FillBlocks(new Cuboidi(4, 1, 4, 5, 2, 5), "game:rock-granite");

    ClientOptions clientOptions =
        new() { PlayerName = "tester", PlayerUid = "uid-tester",
                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) };
    using TestClient client = new(server, clientOptions);

    // Equip the Commoner starter outfit and deterministic Seraph appearance.
    CharacterSystem charSystem =
        server.Api.ModLoader.GetModSystem<CharacterSystem>();
    Assert.IsNotNull(charSystem);
    charSystem.setCharacterClass(client.ServerPlayer.Entity, "commoner",
                                 initializeGear: true);
    EntityBehaviorExtraSkinnable skinnable =
        client.ServerPlayer.Entity.GetBehavior<EntityBehaviorExtraSkinnable>();
    Assert.IsNotNull(skinnable);
    skinnable.selectSkinPart("baseskin", "skin1", retesselateShape: false,
                             playVoice: false);
    skinnable.selectSkinPart("eyecolor", "citron", retesselateShape: false,
                             playVoice: false);
    skinnable.selectSkinPart("underwear", "twopiece", retesselateShape: false,
                             playVoice: false);
    skinnable.selectSkinPart("hairbase", "layered", retesselateShape: false,
                             playVoice: false);
    skinnable.selectSkinPart("hairextra", "none", retesselateShape: false,
                             playVoice: false);
    skinnable.selectSkinPart("haircolor", "eerieblack", retesselateShape: false,
                             playVoice: false);
    skinnable.selectSkinPart("facialexpression", "neutral",
                             retesselateShape: false, playVoice: false);
    skinnable.selectSkinPart("mustache", "none", retesselateShape: false,
                             playVoice: false);
    skinnable.selectSkinPart("beard", "none", retesselateShape: false,
                             playVoice: false);
    client.ServerPlayer.Entity.WatchedAttributes.MarkPathDirty("skinConfig");

    client.SyncWithServer(5);

    GuiDialogCharacterBase openedDialog = null;
    client.DialogOpened += dialog => {
      if (dialog is GuiDialogCharacterBase charDialog) {
        openedDialog = charDialog;
      }
    };

    GuiDialogCharacterBase characterDialog =
        client.FindDialog<GuiDialogCharacterBase>();
    Assert.IsNotNull(characterDialog);
    Assert.IsTrue(client.TriggerHotKey("characterdialog"));

    Assert.IsNotNull(openedDialog,
                     "Expected opening the character dialog to raise " +
                         "DialogOpened.\nServer errors:\n" +
                         server.Logger.FormatCapturedLogs() +
                         "\nClient errors:\n" +
                         client.Logger.FormatCapturedLogs());
    Assert.IsTrue(openedDialog.IsOpened());

    IInventory characterInv =
        client.World.Player.InventoryManager.GetOwnInventory("character");
    Assert.IsNotNull(characterInv);
    Assert.HasCount(15, characterInv);
    int equippedCount = characterInv.Count(slot => !slot.Empty);
    Assert.AreEqual(5, equippedCount,
                    "Expected all 5 Commoner clothing items to be equipped.");

    string pngPath = RenderedDialogPath("character-dialog.png");
    using RenderedDialog rendered =
        client.RenderDialogToPng(openedDialog, pngPath);
    Assert.IsNotNull(rendered);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    // Full layout is 698x567 on Linux (698x553 on Windows) at GuiScale 1.0
    // (Character panel alone is ~415x375), so >650 width verifies the Stats
    // window to the right is included and >500 height verifies the Environment
    // window below is included.
    Assert.IsGreaterThan(650, rendered.Width);
    Assert.IsGreaterThan(500, rendered.Height);
    AssertTightlyCropped(rendered);
    // Whole dialog typically has ~12,400 distinct colors on Linux and ~4,400
    // on Windows (Cairo's font anti-aliasing differs across platforms).
    Assert.IsGreaterThan(2500, rendered.CountDistinctColors());

    // Check the 3D Seraph preview inset directly: the Seraph adds only ~660
    // unique colors to the whole dialog, whereas inside its inset
    // (x=148..325, y=75..360) the empty background has only ~46 dark-brown
    // shades (0 pixels with B > R) vs ~800 colors and ~5,700 cool (B > R)
    // skin/eye pixels when the Seraph renders.
    HashSet<RgbaColor> previewColors = [];
    int coolPixels = 0;
    for (int y = 75; y <= 360; y++) {
      for (int x = 148; x <= 325; x++) {
        RgbaColor px = rendered.GetPixel(x, y);
        previewColors.Add(px);
        if (px.B > px.R) {
          coolPixels++;
        }
      }
    }
    Assert.IsGreaterThan(200, previewColors.Count);
    Assert.IsGreaterThan(1000, coolPixels);

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void OpeningInventoryDialogRendersBackpackAndCraftingGridToPng() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json", "chest.json"];
    options.AllowedItemFiles = ["handbasket.json", "hammer.json", "clay.json"];
    using TestServer server = new(options);

    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");

    using TestClient client =
        new(server,
            new ClientOptions { PlayerName = "tester", PlayerUid = "uid-tester",
                                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) });
    Assert.AreEqual(EnumGameMode.Survival,
                    client.World.Player.WorldData.CurrentGameMode);

    // Equip two handbaskets so survival backpack slots (indices 4+) exist, and
    // populate both the backpack and the 3x3 crafting grid with items.
    IInventory backpack =
        client.ServerPlayer.InventoryManager.GetOwnInventory("backpack");
    Item handbasket =
        server.World.GetItem(new AssetLocation("game:basket-normal-reed"));
    Assert.IsNotNull(handbasket);
    backpack[0].Itemstack = new ItemStack(handbasket);
    backpack[1].Itemstack = new ItemStack(handbasket);
    backpack[0].MarkDirty();
    backpack[1].MarkDirty();
    backpack[4].Itemstack = new ItemStack(
        server.World.GetBlock(new AssetLocation("game:chest-east")));
    backpack[5].Itemstack = new ItemStack(
        server.World.GetItem(new AssetLocation("game:hammer-copper")));
    backpack[6].Itemstack = new ItemStack(
        server.World.GetItem(new AssetLocation("game:clay-blue")), 12);
    for (int i = 4; i <= 6; i++) {
      backpack[i].MarkDirty();
    }

    IInventory crafting =
        client.ServerPlayer.InventoryManager.GetOwnInventory("craftinggrid");
    crafting[0].Itemstack = new ItemStack(
        server.World.GetItem(new AssetLocation("game:clay-blue")), 4);
    crafting[1].Itemstack = new ItemStack(
        server.World.GetBlock(new AssetLocation("game:rock-granite")), 2);
    crafting[0].MarkDirty();
    crafting[1].MarkDirty();

    client.SyncWithServer(5);

    GuiDialogInventory openedDialog = null;
    client.DialogOpened += dialog => {
      if (dialog is GuiDialogInventory invDialog) {
        openedDialog = invDialog;
      }
    };

    Assert.IsTrue(client.TriggerHotKey("inventorydialog"));
    Assert.IsNotNull(openedDialog,
                     "Expected triggering 'inventorydialog' to open " +
                         "GuiDialogInventory.\nServer logs:\n" +
                         server.Logger.FormatCapturedLogs() +
                         "\nClient logs:\n" +
                         client.Logger.FormatCapturedLogs());
    Assert.IsTrue(openedDialog.IsOpened());

    string pngPath = RenderedDialogPath("inventory-dialog.png");
    using RenderedDialog rendered =
        client.RenderDialogToPng(openedDialog, pngPath);
    Assert.IsNotNull(rendered);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(200, rendered.Width);
    Assert.IsGreaterThan(200, rendered.Height);
    AssertTightlyCropped(rendered);
    Assert.IsGreaterThan(50, rendered.CountDistinctColors());

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void OpeningToolModeDialogForHammerOnAnvilRendersModesToPng() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json", "anvil.json"];
    options.AllowedItemFiles = ["hammer.json"];
    using TestServer server = new(options);

    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");

    Block anvil = server.World.GetBlock(
        new AssetLocation("game:anvil-singlehorn-copper"));
    Assert.IsNotNull(anvil);
    BlockPos anvilPos = new(6, 2, 4);
    server.World.BlockAccessor.SetBlock(anvil.Id, anvilPos);

    using TestClient client =
        new(server,
            new ClientOptions { PlayerName = "tester", PlayerUid = "uid-tester",
                                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) });

    Item hammer = server.World.GetItem(new AssetLocation("game:hammer-copper"));
    Assert.IsNotNull(hammer);
    IInventory hotbar =
        client.ServerPlayer.InventoryManager.GetHotbarInventory();
    hotbar[0].Itemstack = new ItemStack(hammer);
    hotbar[0].MarkDirty();
    client.ServerPlayer.InventoryManager.ActiveHotbarSlotNumber = 0;

    client.SyncWithServer(5);

    Block clientAnvil = client.World.BlockAccessor.GetBlock(anvilPos);
    Assert.AreEqual(anvil.Code, clientAnvil.Code);
    ItemSlot activeSlot = client.World.Player.InventoryManager.ActiveHotbarSlot;
    Assert.AreEqual(hammer.Code, activeSlot.Itemstack?.Collectible.Code);

    // ItemHammer.GetToolModes only returns smithing modes when targeting a
    // BlockAnvil.
    BlockSelection anvilSelection = new(anvilPos, BlockFacing.UP, clientAnvil);
    client.World.Player.Entity.BlockSelection = anvilSelection;
    SkillItem[] modes = activeSlot.Itemstack.Collectible.GetToolModes(
        activeSlot, client.World.Player, anvilSelection);
    Assert.IsNotNull(modes);
    Assert.HasCount(6, modes);

    GuiDialogToolMode openedDialog = null;
    client.DialogOpened += dialog => {
      if (dialog is GuiDialogToolMode toolModeDialog) {
        openedDialog = toolModeDialog;
      }
    };

    Assert.IsTrue(client.TriggerHotKey("toolmodeselect"));
    Assert.IsNotNull(openedDialog,
                     "Expected triggering 'toolmodeselect' while holding a " +
                         "hammer over an anvil to open GuiDialogToolMode.\n" +
                         "Server logs:\n" + server.Logger.FormatCapturedLogs() +
                         "\nClient logs:\n" +
                         client.Logger.FormatCapturedLogs());
    Assert.IsTrue(openedDialog.IsOpened());

    string pngPath = RenderedDialogPath("tool-mode-hammer-anvil.png");
    using RenderedDialog rendered =
        client.RenderDialogToPng(openedDialog, pngPath);
    Assert.IsNotNull(rendered);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(200, rendered.Width);
    Assert.IsGreaterThan(60, rendered.Height);
    AssertTightlyCropped(rendered);
    Assert.IsGreaterThan(50, rendered.CountDistinctColors());

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void HudStatbarRendersHealthSatietyOxygenAndTemporalGearToPng() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json"];
    options.AllowedItemFiles = ["hammer.json"];
    using TestServer server = new(options);

    // Enable temporal stability before TestClient initializes HudHotbar so the
    // temporal gear texture is generated.
    server.World.Config.SetBool("temporalStability", true);
    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");

    using TestClient client =
        new(server,
            new ClientOptions { PlayerName = "tester", PlayerUid = "uid-tester",
                                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) });

    IInventory hotbarInv =
        client.ServerPlayer.InventoryManager.GetHotbarInventory();
    hotbarInv[0].Itemstack = new ItemStack(
        server.World.GetItem(new AssetLocation("game:hammer-copper")));
    hotbarInv[0].MarkDirty();

    // Lower health, saturation, oxygen (oxygen hides when full), and temporal
    // stability so all bars and the gear render visibly.
    SyncedTreeAttribute attrs = client.ServerPlayer.Entity.WatchedAttributes;
    ITreeAttribute health = attrs.GetOrAddTreeAttribute("health");
    health.SetFloat("currenthealth", 10f);
    health.SetFloat("maxhealth", 15f);
    attrs.MarkPathDirty("health");

    ITreeAttribute hunger = attrs.GetOrAddTreeAttribute("hunger");
    hunger.SetFloat("currentsaturation", 900f);
    hunger.SetFloat("maxsaturation", 1500f);
    attrs.MarkPathDirty("hunger");

    ITreeAttribute oxygen = attrs.GetOrAddTreeAttribute("oxygen");
    oxygen.SetFloat("currentoxygen", 24000f);
    oxygen.SetFloat("maxoxygen", 40000f);
    attrs.MarkPathDirty("oxygen");

    attrs.SetDouble("temporalStability", 0.75);
    attrs.MarkPathDirty("temporalStability");

    // PhysicsManager broadcasts dirty WatchedAttributes every 200 ms on a
    // background task; step server and client together until the lowered stats
    // and hotbar item arrive (each client step also runs HudStatbar's 20 ms
    // tick listener to refresh the bars).
    Assert.IsTrue(
        client.StepUntil(() => {
          SyncedTreeAttribute clientAttrs =
              client.World.Player.Entity.WatchedAttributes;
          return clientAttrs.GetTreeAttribute("health")?.GetFloat(
                     "currenthealth") < 12f &&
                 clientAttrs.GetTreeAttribute("hunger")?.GetFloat(
                     "currentsaturation") < 1200f &&
                 clientAttrs.GetTreeAttribute("oxygen")?.GetFloat(
                     "currentoxygen") < 35000f &&
                 clientAttrs.GetDouble("temporalStability", 1.0) < 0.9 &&
                 !client.World.Player.InventoryManager.GetHotbarInventory()[0]
                      .Empty;
        }),
        "Expected updated player stats and hotbar item to sync to the client.");

    HudStatbar statbar = client.FindDialog<HudStatbar>();
    HudHotbar hotbar = client.FindDialog<HudHotbar>();
    Assert.IsNotNull(statbar);
    Assert.IsNotNull(hotbar);
    Assert.IsTrue(statbar.IsOpened());
    Assert.IsTrue(hotbar.IsOpened());

    string pngPath = RenderedDialogPath("hud-statbar.png");
    using RenderedDialog rendered =
        client.RenderDialogsToPng([hotbar, statbar], pngPath);
    Assert.IsNotNull(rendered);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(700, rendered.Width);
    Assert.IsGreaterThan(80, rendered.Height);
    AssertTightlyCropped(rendered);
    Assert.IsGreaterThan(50, rendered.CountDistinctColors());

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void OpeningWorldMapDialogRendersTerrainAndWaypointToPng() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles =
        ["rock.json", "snowlayer.json", "snowblock.json", "water.json"];
    using TestServer server = new(options);

    // Paint distinct terrain features using blocks that do not require Tier 3+
    // GenBlockLayers (unlike BlockSoil) so the map shows land, elevation,
    // snow, and water.
    server.FillBlocks(new Cuboidi(0, 2, 0, 64, 3, 64), "game:rock-granite");
    server.FillBlocks(new Cuboidi(6, 3, 6, 22, 6, 20), "game:snowblock");
    server.FillBlocks(new Cuboidi(26, 2, 10, 46, 3, 30), "game:water-still-7");

    // Size the virtual window large enough for the 1200x800 world map dialog,
    // its left-hand layer tabs, and the right-hand Prospecting panel.
    using TestClient client =
        new(server,
            new ClientOptions { PlayerName = "tester", PlayerUid = "uid-tester",
                                SpawnPosition = new Vec3d(16.5, 4.0, 16.5),
                                WindowWidth = 1700, WindowHeight = 960 });

    client.SyncWithServer(8);
    client.Api.SendChatMessage("/waypoint addat =24 =3 =20 true red Camp");
    client.SyncWithServer(5);

    Assert.IsTrue(client.TriggerHotKey("worldmapdialog"));
    WorldMapManager mapManager =
        client.Api.ModLoader.GetModSystem<WorldMapManager>();
    Assert.IsNotNull(mapManager);
    GuiDialogWorldMap worldMapDlg = mapManager.worldMapDlg;
    Assert.IsNotNull(worldMapDlg);
    Assert.IsTrue(worldMapDlg.IsOpened());
    Assert.AreEqual(EnumDialogType.Dialog, worldMapDlg.DialogType);

    WaypointMapLayer waypointLayer =
        mapManager.MapLayers.OfType<WaypointMapLayer>().FirstOrDefault();
    Assert.IsNotNull(waypointLayer);

    // Pump ticks while WorldMapManager's background map-layer thread generates
    // chunk map images and WaypointMapLayer syncs the new waypoint.
    Stopwatch sw = Stopwatch.StartNew();
    while (sw.ElapsedMilliseconds < 5000) {
      client.SyncWithServer(1, 100);
      if (waypointLayer.ownWaypoints.Count >= 1 &&
          sw.ElapsedMilliseconds >= 400) {
        break;
      }
      Thread.Sleep(25);
    }

    Assert.IsGreaterThanOrEqualTo(
        1, waypointLayer.ownWaypoints.Count,
        "Expected the Camp waypoint to sync to the client.\nServer logs:\n" +
            server.Logger.FormatCapturedLogs() + "\nClient logs:\n" +
            client.Logger.FormatCapturedLogs());

    string pngPath = RenderedDialogPath("world-map-dialog.png");
    using RenderedDialog rendered =
        client.RenderDialogToPng(worldMapDlg, pngPath);
    Assert.IsNotNull(rendered);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(1000, rendered.Width);
    Assert.IsGreaterThan(700, rendered.Height);
    AssertTightlyCropped(rendered);
    Assert.IsGreaterThan(50, rendered.CountDistinctColors());

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void RightClickingBarrelOpensAndRendersLiquidAndRecipeDialogToPng() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles =
        ["rock.json", "snowlayer.json", "barrel.json", "linen.json"];
    options.AllowedItemFiles = ["limewaterportion.json", "hide.json"];
    options.OtherAllowedAssetFiles[AssetCategory.recipes] =
        ["soakedhide-lime.json"];
    using TestServer server = new(options);

    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");

    Block barrel = server.World.GetBlock(new AssetLocation("game:barrel"));
    Assert.IsNotNull(barrel);
    BlockPos barrelPos = new(6, 2, 4);
    server.World.BlockAccessor.SetBlock(barrel.Id, barrelPos);
    BlockEntityBarrel serverBarrel = server.World.BlockAccessor.GetBlockEntity(
        barrelPos) as BlockEntityBarrel;
    Assert.IsNotNull(serverBarrel);

    // 20 litres of limewater (100 items/litre -> 40% fill) plus a small raw
    // hide matches soakedhidelime (20 h sealing).
    serverBarrel.Inventory[1].Itemstack = new ItemStack(
        server.World.GetItem(new AssetLocation("game:limewaterportion")), 2000);
    serverBarrel.Inventory[0].Itemstack = new ItemStack(
        server.World.GetItem(new AssetLocation("game:hide-raw-small")), 1);
    serverBarrel.Inventory[0].MarkDirty();
    serverBarrel.Inventory[1].MarkDirty();
    serverBarrel.MarkDirty(true);
    Assert.IsNotNull(serverBarrel.CurrentRecipe);

    using TestClient client =
        new(server,
            new ClientOptions { PlayerName = "tester", PlayerUid = "uid-tester",
                                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) });

    client.SyncWithServer(5);
    Block clientBarrel = client.World.BlockAccessor.GetBlock(barrelPos);
    BlockEntityBarrel clientBarrelBe =
        client.World.BlockAccessor.GetBlockEntity(barrelPos)
            as BlockEntityBarrel;
    Assert.IsNotNull(clientBarrelBe);
    Assert.IsNotNull(clientBarrelBe.CurrentRecipe);

    GuiDialogBarrel openedDialog = null;
    client.DialogOpened += dialog => {
      if (dialog is GuiDialogBarrel barrelDialog) {
        openedDialog = barrelDialog;
      }
    };

    client.RightClick(
        new BlockSelection(barrelPos, BlockFacing.WEST, clientBarrel));
    Assert.IsTrue(client.StepUntil(() => openedDialog != null),
                  "Expected right-clicking the barrel to open " +
                      "GuiDialogBarrel.\nServer logs:\n" +
                      server.Logger.FormatCapturedLogs() + "\nClient logs:\n" +
                      client.Logger.FormatCapturedLogs());
    Assert.IsTrue(openedDialog.IsOpened());

    string pngPath = RenderedDialogPath("barrel-dialog.png");
    using RenderedDialog rendered =
        client.RenderDialogToPng(openedDialog, pngPath);
    Assert.IsNotNull(rendered);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(200, rendered.Width);
    Assert.IsGreaterThan(200, rendered.Height);
    AssertTightlyCropped(rendered);
    Assert.IsGreaterThan(50, rendered.CountDistinctColors());

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void CrouchRightClickingClayRendersRecipeSelectorToPng() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.AllowedBlockFiles = [
      "rock.json", "snowlayer.json", "clayform.json", "bowl.json", "crock.json",
      "jug.json"
    ];
    options.AllowedItemFiles = [
      "clay.json", "clayworkitem.json", "waterportion.json", "honeyportion.json"
    ];
    options.OtherAllowedAssetFiles[AssetCategory.recipes] =
        ["bowl.json", "crock.json", "jug.json"];
    using TestServer server = new(options);

    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");

    using TestClient client =
        new(server,
            new ClientOptions { PlayerName = "tester", PlayerUid = "uid-tester",
                                SpawnPosition = new Vec3d(4.5, 2.0, 4.5) });

    Item clay = server.World.GetItem(new AssetLocation("game:clay-blue"));
    Assert.IsNotNull(clay);
    IInventory hotbar =
        client.ServerPlayer.InventoryManager.GetHotbarInventory();
    hotbar[0].Itemstack = new ItemStack(clay, 16);
    hotbar[0].MarkDirty();
    client.ServerPlayer.InventoryManager.ActiveHotbarSlotNumber = 0;

    client.SyncWithServer(5);
    BlockPos floorPos = new(5, 1, 4);
    Block clientGranite = client.World.BlockAccessor.GetBlock(floorPos);

    GuiDialogBlockEntityRecipeSelector openedDialog = null;
    client.DialogOpened += dialog => {
      if (dialog is GuiDialogBlockEntityRecipeSelector selectorDialog) {
        openedDialog = selectorDialog;
      }
    };

    BlockPos clayFormPos = floorPos.UpCopy();
    client.RightClick(
        new BlockSelection(floorPos, BlockFacing.UP, clientGranite),
        shiftKey: true);
    // GuiDialogBlockEntityRecipeSelector opens immediately on the client via
    // local prediction, so wait for both the dialog and the server-side
    // BlockEntityClayForm creation.
    Assert.IsTrue(
        client.StepUntil(() => openedDialog != null &&
                               server.World.BlockAccessor.GetBlockEntity(
                                   clayFormPos) is BlockEntityClayForm),
        "Expected crouch-right-clicking with clay to open " +
            "GuiDialogBlockEntityRecipeSelector and create " +
            "BlockEntityClayForm.\nServer logs:\n" +
            server.Logger.FormatCapturedLogs() + "\nClient logs:\n" +
            client.Logger.FormatCapturedLogs());
    Assert.IsTrue(openedDialog.IsOpened());

    Assert.IsInstanceOfType<BlockEntityClayForm>(
        client.World.BlockAccessor.GetBlockEntity(clayFormPos));
    Assert.IsInstanceOfType<BlockEntityClayForm>(
        server.World.BlockAccessor.GetBlockEntity(clayFormPos));

    string pngPath = RenderedDialogPath("clay-forming-recipe-selector.png");
    using RenderedDialog rendered =
        client.RenderDialogToPng(openedDialog, pngPath);
    Assert.IsNotNull(rendered);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(250, rendered.Width);
    Assert.IsGreaterThan(150, rendered.Height);
    AssertTightlyCropped(rendered);
    Assert.IsGreaterThan(50, rendered.CountDistinctColors());

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void OpeningSurvivalHandbookRendersSearchAndDetailToPng() {
    ServerOptions options = ServerOptions.EmptyWorld();
    options.LoadLang = true;
    options.AllowedBlockFiles = ["rock.json", "snowlayer.json", "chest.json"];
    options.AllowedItemFiles = ["plank.json", "metalnailsandstrips.json"];
    options.OtherAllowedAssetFiles[AssetCategory.recipes] = ["chest.json"];
    using TestServer server = new(options);

    server.FillBlocks(new Cuboidi(4, 1, 4, 7, 2, 5), "game:rock-granite");

    // The handbook starts at y = 70 and needs more than 728 px height so its
    // bottom border is not clipped.
    using TestClient client =
        new(server,
            new ClientOptions { PlayerName = "tester", PlayerUid = "uid-tester",
                                SpawnPosition = new Vec3d(4.5, 2.0, 4.5),
                                WindowHeight = 800 });

    GuiDialogSurvivalHandbook openedDialog = null;
    client.DialogOpened += dialog => {
      if (dialog is GuiDialogSurvivalHandbook handbook) {
        openedDialog = handbook;
      }
    };

    Assert.IsTrue(client.TriggerHotKey("handbook"));
    Assert.IsNotNull(openedDialog,
                     "Expected triggering 'handbook' to open " +
                         "GuiDialogSurvivalHandbook.\nServer logs:\n" +
                         server.Logger.FormatCapturedLogs() +
                         "\nClient logs:\n" +
                         client.Logger.FormatCapturedLogs());
    Assert.IsTrue(openedDialog.IsOpened());

    Block chest = client.World.GetBlock(new AssetLocation("game:chest-east"));
    Assert.IsNotNull(chest);
    ItemStack chestStack =
        chest.GetHandBookStacks(client.Api)?.FirstOrDefault() ??
        new ItemStack(chest);
    string chestPageCode =
        GuiHandbookItemStackPage.PageCodeForStack(chestStack);

    // Wait for GuiDialogHandbook's background page-indexing task to populate
    // the chest page before exercising search and opening the detail view.
    bool foundPage = false;
    Stopwatch sw = Stopwatch.StartNew();
    while (sw.ElapsedMilliseconds < 5000) {
      client.StepTicks(1, 50);
      openedDialog.Search("chest");
      if (openedDialog.OpenDetailPageFor(chestPageCode)) {
        foundPage = true;
        break;
      }
      Thread.Sleep(10);
    }

    Assert.IsTrue(foundPage,
                  $"Expected handbook to index page '{chestPageCode}'.");

    string pngPath = RenderedDialogPath("survival-handbook-dialog.png");
    using RenderedDialog rendered =
        client.RenderDialogToPng(openedDialog, pngPath);
    Assert.IsNotNull(rendered);
    Assert.IsTrue(File.Exists(pngPath), $"Expected PNG at {pngPath}.");
    Assert.IsGreaterThan(500, rendered.Width);
    Assert.IsGreaterThan(500, rendered.Height);
    AssertTightlyCropped(rendered);
    Assert.IsGreaterThan(50, rendered.CountDistinctColors());

    AssertNoErrors(server, client);
  }

  [TestMethod]
  public void RgbaColorConvertsToAndFromSkiaVsAndDrawingColors() {
    RgbaColor original = new(12, 34, 56, 78);

    SKColor sk = original.ToSKColor();
    Assert.AreEqual(original.R, sk.Red);
    Assert.AreEqual(original.G, sk.Green);
    Assert.AreEqual(original.B, sk.Blue);
    Assert.AreEqual(original.A, sk.Alpha);
    Assert.AreEqual(original, RgbaColor.FromSKColor(sk));

    VSColor vs = original.ToVSColor();
    Assert.AreEqual(original.R, vs.R);
    Assert.AreEqual(original.G, vs.G);
    Assert.AreEqual(original.B, vs.B);
    Assert.AreEqual(original.A, vs.A);
    Assert.AreEqual(original, RgbaColor.FromVSColor(vs));

    Color drawing = original.ToDrawingColor();
    Assert.AreEqual(original.R, drawing.R);
    Assert.AreEqual(original.G, drawing.G);
    Assert.AreEqual(original.B, drawing.B);
    Assert.AreEqual(original.A, drawing.A);
    Assert.AreEqual(original, RgbaColor.FromDrawingColor(drawing));
  }

  private static string RenderedDialogPath(string fileName) {
    return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        "rendered-dialogs", fileName);
  }

  private static void AssertTightlyCropped(RenderedDialog rendered) {
    bool topOpaque = false;
    bool bottomOpaque = false;
    for (int x = 0; x < rendered.Width; x++) {
      if (rendered.GetPixel(x, 0).A > 0) {
        topOpaque = true;
      }
      if (rendered.GetPixel(x, rendered.Height - 1).A > 0) {
        bottomOpaque = true;
      }
    }
    bool leftOpaque = false;
    bool rightOpaque = false;
    for (int y = 0; y < rendered.Height; y++) {
      if (rendered.GetPixel(0, y).A > 0) {
        leftOpaque = true;
      }
      if (rendered.GetPixel(rendered.Width - 1, y).A > 0) {
        rightOpaque = true;
      }
    }
    Assert.IsTrue(topOpaque, "Expected top edge to contain visible pixels.");
    Assert.IsTrue(bottomOpaque,
                  "Expected bottom edge to contain visible pixels.");
    Assert.IsTrue(leftOpaque, "Expected left edge to contain visible pixels.");
    Assert.IsTrue(rightOpaque,
                  "Expected right edge to contain visible pixels.");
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
