namespace Delightful.StoryTest.Test;

[TestClass]
public class ExternalModsTest {
  [TestMethod]
  public void RejectsUndefinedPlayStyleWithActionableError() {
    ServerOptions options = ServerOptions.AssetsOnly();
    options.ServerArgs.PlayStyle = "creativebuilding";

    InvalidOperationException ex =
        Assert.ThrowsExactly<InvalidOperationException>(
            () => new TestServer(options));
    Assert.Contains("creativebuilding", ex.Message);
    Assert.Contains("LoadCreativeMod", ex.Message);
  }
}
