namespace Delightful.StoryTest.Test;

[TestClass]
public class TierSkippingTest {
  private sealed class TestSkippedException : Exception {
    public TestSkippedException() {}
    public TestSkippedException(string message) : base(message) {}
    public TestSkippedException(string message, Exception innerException)
        : base(message, innerException) {}
  }

  private static class FakeNUnitAssert {
    public static void Ignore(string message) =>
        throw new TestSkippedException("nunit:" + message);
  }

  private static class FakeTUnitSkip {
    public static void
    Test(string reason) => throw new TestSkippedException("tunit:" + reason);
  }

  [TestMethod]
  public void ServerOptionsPresetsPopulateExpectedTiers() {
    Assert.AreEqual(1, ServerOptions.AssetsOnly().Tier);
    Assert.AreEqual(2, new ServerOptions().Tier);
    Assert.AreEqual(2, ServerOptions.EmptyWorld().Tier);
    Assert.AreEqual(3, ServerOptions.SuperflatWorld(false).Tier);
    Assert.AreEqual(4, ServerOptions.SuperflatWorld(true).Tier);
    Assert.AreEqual(5, ServerOptions.StandardWorld(12345).Tier);
  }

  [TestMethod]
  public void ParseMaxTierHandlesEmptyValidAndInvalidValues() {
    Assert.AreEqual(int.MaxValue, ServerOptions.ParseMaxTier(null));
    Assert.AreEqual(int.MaxValue, ServerOptions.ParseMaxTier("   "));
    Assert.AreEqual(3, ServerOptions.ParseMaxTier(" 3 "));

    InvalidOperationException ex =
        Assert.ThrowsExactly<InvalidOperationException>(
            () => ServerOptions.ParseMaxTier("not-a-number"));
    Assert.Contains(ServerOptions.MaxTierEnvironmentVariable, ex.Message);
  }

  [TestMethod]
  public void TestServerSkipsBeforeBootWhenTierExceedsMaxTier() {
    int originalMaxTier = ServerOptions.MaxTier;
    try {
      string capturedReason = null;
      ServerOptions.MaxTier = 2;

      ServerOptions tier3 = ServerOptions.SuperflatWorld(false);
      Assert.IsNotNull(tier3.SkipHandler);
      Assert.ThrowsExactly<ArgumentNullException>(() => tier3.SkipHandler =
                                                      null);

      tier3.SkipHandler = reason => {
        capturedReason = reason;
        throw new TestSkippedException(reason);
      };

      Assert.ThrowsExactly<TestSkippedException>(() => new TestServer(tier3));
      Assert.IsNotNull(capturedReason);
      Assert.Contains("Tier 3", capturedReason);
      Assert.Contains("2", capturedReason);

      tier3.SkipHandler =
          _ => {};
      Assert.ThrowsExactly<InvalidOperationException>(
          () => new TestServer(tier3));
    } finally {
      ServerOptions.MaxTier = originalMaxTier;
    }
  }

  [TestMethod]
  public void TestSkipperUnwrapsMsTestInconclusiveException() {
    Action<string> skipper = TestSkipper.TryResolveFrameworkSkipper(
        AppDomain.CurrentDomain.GetAssemblies());
    Assert.IsNotNull(skipper);

    AssertInconclusiveException ex =
        Assert.ThrowsExactly<AssertInconclusiveException>(
            () => skipper("tier limit"));
    Assert.Contains("tier limit", ex.Message);
  }

  [TestMethod]
  public void TestSkipperReturnsNullWhenNoTestFrameworkIsLoaded() {
    Assert.IsNull(
        TestSkipper.TryResolveFrameworkSkipper([typeof(TestSkipper).Assembly]));
  }

  [TestMethod]
  public void TestSkipperSupportsNUnitTUnitXUnitV3AndExplainsXUnitV2() {
    Action<string> nunit = TestSkipper.TryResolveFrameworkSkipper(
        name =>
            name == "NUnit.Framework.Assert" ? typeof(FakeNUnitAssert) : null,
        []);
    Assert.IsNotNull(nunit);
    TestSkippedException nunitEx =
        Assert.ThrowsExactly<TestSkippedException>(() => nunit("tier 4"));
    Assert.AreEqual("nunit:tier 4", nunitEx.Message);

    Action<string> tunit = TestSkipper.TryResolveFrameworkSkipper(
        name => name == "TUnit.Core.Skip" ? typeof(FakeTUnitSkip) : null, []);
    Assert.IsNotNull(tunit);
    TestSkippedException tunitEx =
        Assert.ThrowsExactly<TestSkippedException>(() => tunit("tier 5"));
    Assert.AreEqual("tunit:tier 5", tunitEx.Message);

    Action<string> xunitV3 = TestSkipper.TryResolveFrameworkSkipper(
        _ => null, ["xunit.v3.core"]);
    Assert.IsNotNull(xunitV3);
    Exception xunitV3Ex =
        Assert.ThrowsExactly<Exception>(() => xunitV3("tier 3"));
    Assert.AreEqual("$XunitDynamicSkip$tier 3", xunitV3Ex.Message);

    Action<string> xunitV2 = TestSkipper.TryResolveFrameworkSkipper(
        _ => null, ["xunit.core"]);
    Assert.IsNotNull(xunitV2);
    InvalidOperationException xunitV2Ex =
        Assert.ThrowsExactly<InvalidOperationException>(() =>
                                                            xunitV2("tier 3"));
    Assert.Contains("SkipHandler", xunitV2Ex.Message);
  }
}
