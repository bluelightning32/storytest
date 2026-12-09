using Vintagestory.API.Server;

namespace Delightful.StoryTest.Test;

[TestClass]
public class BlockAccess {
  [TestMethod]
  public void WorldMap() {
    using TestServer server = new();

    Assert.IsNotNull(server.Server.WorldMap);
    Assert.IsNotNull(server.Server.WorldMap.All);
  }
}
