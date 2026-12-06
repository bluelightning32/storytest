using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.Server;

namespace Delightful.StoryTest.Test;

[TestClass]
public class LoadAssets {
  [TestMethod]
  public void VSItemsFiltered() {
    ServerOptions allowFruit = new() { AllowedItemFiles = ["fruit.json"] };
    using TestServer onlyFruit = ServerApiWithAssets.Create(allowFruit);

    ServerOptions allowFirestarter =
        new() { AllowedItemFiles = ["firestarter.json"] };
    using TestServer onlyFirestarter =
        ServerApiWithAssets.Create(allowFirestarter);

    Item pineapple =
        onlyFruit.World.GetItem(new AssetLocation("game:fruit-pineapple"));
    Assert.IsNotNull(pineapple);
    Assert.AreEqual(EnumFoodCategory.Fruit,
                    pineapple.NutritionProps.FoodCategory);

    Assert.IsNull(
        onlyFruit.World.GetItem(new AssetLocation("game:firestarter")));
    Assert.IsNotNull(
        onlyFirestarter.World.GetItem(new AssetLocation("game:firestarter")));
  }

  [TestMethod]
  public void VSBlocksFiltered() {
    ServerOptions allowBowl = new() {
      AllowedBlockFiles = ["bowl-meal.json"],
    };
    using TestServer onlyBowl = ServerApiWithAssets.Create(allowBowl);

    ServerOptions allowEgg = new() {
      AllowedBlockFiles =
          [
            "egg.json",
          ],
    };
    using TestServer onlyEgg = ServerApiWithAssets.Create(allowEgg);

    Assert.IsNotNull(
        onlyBowl.World.GetBlock(new AssetLocation("game:bowl-blue-meal")));

    Assert.IsNull(
        onlyBowl.World.GetBlock(new AssetLocation("game:egg-chicken-1")));
    Assert.IsNotNull(
        onlyEgg.World.GetBlock(new AssetLocation("game:egg-chicken-1")));
  }

  [TestMethod]
  public void CanAddPlayers() {
    using TestServer server = ServerApiWithAssets.Create(new());
    ServerPlayer player1 = server.GetOrAddPlayer("fake-name-1", "fake-uid-1");
    Assert.AreEqual(server.GetOrAddPlayer("fake-name-1", "fake-uid-1"),
                    player1);

    Assert.AreNotEqual(server.GetOrAddPlayer("fake-name-2", "fake-uid-2"),
                       player1);
  }

  [TestMethod]
  public void LangFallback() {
    using TestServer server = ServerApiWithAssets.Create(new());

    // Loading the translation files was skipped. Verify that translation
    // fallback works: keys return themselves.
    Assert.AreEqual("missing key", Lang.Get("missing key"));
    Assert.AreEqual("missing key name", Lang.Get("missing key {0}", "name"));

    // Because loading the locales was skipped, it defaults to en.
    Assert.AreEqual("en", Lang.CurrentLocale);
  }

  [TestMethod]
  public void NotShuttingDown() {
    using TestServer server = ServerApiWithAssets.Create(new());

    // This verifies that server.Server.exitState was initialized.
    Assert.IsFalse(server.Api.Server.IsShuttingDown);
  }
}
