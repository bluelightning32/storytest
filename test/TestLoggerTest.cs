using System.Collections.Immutable;

using Vintagestory.API.Common;

namespace Delightful.StoryTest.Test;

[TestClass]
public class TestLoggerTest {
  private static class FakeNUnitTestContext {
    public static TextWriter Out { get; set; }
  }

  private interface IFakeXUnitOutputHelper {
    void WriteLine(string message);
  }

  private interface IFakeXUnitContext {
    IFakeXUnitOutputHelper TestOutputHelper { get; }
  }

  private class FakeXUnitOutputHelper : IFakeXUnitOutputHelper {
    public readonly List<string> Lines = [];

    public void WriteLine(string message) { Lines.Add(message); }
  }

  private class FakeXUnitTestContext : IFakeXUnitContext {
    public static IFakeXUnitContext Current { get; set; }
    public IFakeXUnitOutputHelper TestOutputHelper { get; set; }
  }

  private class FakeTUnitOutput {
    public readonly List<string> Lines = [];

    public void WriteLine(string message) { Lines.Add(message); }
  }

  private class FakeTUnitWriterContext {
    public static FakeTUnitWriterContext Current { get; set; }
    public TextWriter OutputWriter { get; set; }
  }

  private class FakeTUnitOutputContext {
    public static FakeTUnitOutputContext Current { get; set; }
    public FakeTUnitOutput Output { get; set; }
  }

  [TestMethod]
  public void CapturesLogsInMemoryByDefaultAndSupportsDisablingCapture() {
    TestLogger logger = new();
    Assert.IsTrue(logger.CaptureLogs);
    Assert.IsFalse(logger.IsOutputEnabled);

    logger.Notification("startup {0}", 1);
    logger.Warning("minor warning");
    logger.Error("real error");

    ImmutableList<LogEntry> snapshot = logger.Entries;
    Assert.HasCount(3, snapshot);
    Assert.HasCount(1, logger.Warnings);
    Assert.HasCount(1, logger.Errors);
    Assert.AreEqual("startup 1", snapshot[0].Message);
    Assert.AreEqual("minor warning", logger.Warnings[0]);
    Assert.AreEqual("real error", logger.Errors[0]);

    logger.CaptureLogs = false;
    logger.Notification("ignored while capture disabled");
    Assert.HasCount(3, logger.Entries);

    logger.ClearCapturedLogs();
    Assert.IsEmpty(logger.Entries);
    Assert.HasCount(3, snapshot);
  }

  [TestMethod]
  public void EnableOutputCanReplayCapturedEntries() {
    List<string> emitted = [];
    TestLogger logger = new();
    logger.Notification("before-1");
    logger.Warning("{ \"code\": \"coin\" }");
    Assert.IsEmpty(emitted);

    logger.EnableOutput(emitted.Add, true);
    Assert.IsTrue(logger.IsOutputEnabled);
    Assert.HasCount(2, emitted);
    Assert.Contains("before-1", emitted[0]);
    Assert.Contains("{ \"code\": \"coin\" }", emitted[1]);

    logger.Notification("after-1");
    Assert.HasCount(3, emitted);
    Assert.Contains("after-1", emitted[2]);

    logger.DisableOutput();
    Assert.IsFalse(logger.IsOutputEnabled);
    logger.Notification("after-disabled");
    Assert.HasCount(3, emitted);
  }

  [TestMethod]
  public void EnableOutputCanEmitOnlyNewEntries() {
    List<string> emitted = [];
    TestLogger logger = new();
    logger.Notification("before-only");
    Assert.IsEmpty(emitted);

    logger.EnableOutput(emitted.Add, false);
    Assert.IsTrue(logger.IsOutputEnabled);
    Assert.IsEmpty(emitted);

    logger.Notification("after-enabled");
    Assert.HasCount(1, emitted);
    Assert.Contains("after-enabled", emitted[0]);
  }

  [TestMethod]
  public void ServerOptionsLogToEnablesForwarding() {
    List<string> emitted = [];
    ServerOptions options = new();
    Assert.IsInstanceOfType<TestLogger>(options.Logger);
    Assert.IsFalse(((TestLogger)options.Logger).IsOutputEnabled);
    Assert.ThrowsExactly<ArgumentNullException>(() => options.LogTo(null));

    options.LogTo(emitted.Add);
    Assert.IsTrue(((TestLogger)options.Logger).IsOutputEnabled);

    options.Logger = null;
    options.LogTo(emitted.Add);
    Assert.IsInstanceOfType<TestLogger>(options.Logger);
    Assert.IsTrue(((TestLogger)options.Logger).IsOutputEnabled);
  }

  [TestMethod]
  public void EnableTestContextLoggingDetectsLoadedMstestAtRuntime() {
    TestLogger logger = new();
    logger.Notification("detected mstest line");
    logger.EnableTestContextLogging(true);
    Assert.IsTrue(logger.IsOutputEnabled);
    logger.EnableTestContextLogging(true);
    logger.Notification("subsequent mstest line");

    ServerOptions options = new();
    options.LogToTestContext();
    Assert.IsTrue(((TestLogger)options.Logger).IsOutputEnabled);
  }

  [TestMethod]
  public void
  CreateTestContextWriterSupportsNUnitXUnitV3TUnitAndThrowsWhenMissing() {
    try {
      using StringWriter nunitWriter = new();
      FakeNUnitTestContext.Out = nunitWriter;
      Action<string> nunitLog = TestLogger.CreateTestContextWriter(
          name => name == "NUnit.Framework.TestContext"
                      ? typeof(FakeNUnitTestContext)
                      : null);
      nunitLog("nunit line");
      Assert.Contains("nunit line", nunitWriter.ToString());

      FakeXUnitOutputHelper xunitHelper = new();
      Action<string> xunitLog = TestLogger.CreateTestContextWriter(
          name => name == "Xunit.TestContext" ? typeof(FakeXUnitTestContext)
                                              : null);
      FakeXUnitTestContext.Current = null;
      xunitLog("ignored without current");
      FakeXUnitTestContext xunitContext = new();
      FakeXUnitTestContext.Current = xunitContext;
      xunitLog("ignored without helper");
      xunitContext.TestOutputHelper = xunitHelper;
      xunitLog("xunit line");
      Assert.HasCount(1, xunitHelper.Lines);
      Assert.AreEqual("xunit line", xunitHelper.Lines[0]);

      using StringWriter tunitTextWriter = new();
      Action<string> tunitWriterLog = TestLogger.CreateTestContextWriter(
          name => name == "TUnit.Core.TestContext"
                      ? typeof(FakeTUnitWriterContext)
                      : null);
      FakeTUnitWriterContext.Current = null;
      tunitWriterLog("ignored without tunit current");
      FakeTUnitWriterContext.Current =
          new FakeTUnitWriterContext { OutputWriter = tunitTextWriter };
      tunitWriterLog("tunit writer line");
      Assert.Contains("tunit writer line", tunitTextWriter.ToString());

      FakeTUnitOutput tunitOutput = new();
      Action<string> tunitOutputLog = TestLogger.CreateTestContextWriter(
          name => name == "TUnit.Core.TestContext"
                      ? typeof(FakeTUnitOutputContext)
                      : null);
      FakeTUnitOutputContext.Current = null;
      tunitOutputLog("ignored without tunit output current");
      FakeTUnitOutputContext.Current =
          new FakeTUnitOutputContext { Output = tunitOutput };
      tunitOutputLog("tunit output line");
      Assert.HasCount(1, tunitOutput.Lines);
      Assert.AreEqual("tunit output line", tunitOutput.Lines[0]);

      InvalidOperationException ex =
          Assert.ThrowsExactly<InvalidOperationException>(
              () => TestLogger.CreateTestContextWriter(
                  _ => null));
      Assert.Contains("EnableOutput", ex.Message);
      Assert.Contains("LogTo", ex.Message);
    } finally {
      FakeNUnitTestContext.Out = null;
      FakeXUnitTestContext.Current = null;
      FakeTUnitWriterContext.Current = null;
      FakeTUnitOutputContext.Current = null;
    }
  }

  [TestMethod]
  public void TestServerExposesCapturedStartupLogsByDefault() {
    ServerOptions options = ServerOptions.AssetsOnly();
    options.AllowedBlockFiles = ["rock.json"];
    using TestServer server = new(options);
    Assert.IsNotNull(server.Logger);
    Assert.IsNotEmpty(server.Logger.Entries);
    Assert.Contains((LogEntry e) => e.Message.Contains("Launching server..."),
                    server.Logger.GetEntries(EnumLogType.Event));
    Assert.Contains((LogEntry e) => e.Message.Contains("No modinfo.json found"),
                    server.Logger.GetEntries(EnumLogType.Notification));
    Assert.DoesNotContain((string message) =>
                              message.Contains("Missing modinfo.json"),
                          server.Logger.Errors);
    string formatted = server.Logger.FormatCapturedLogs();
    Assert.Contains("[Event]", formatted);
    Assert.Contains("Launching server...", formatted);
    Assert.Contains("[Notification]", formatted);
    Assert.Contains("No modinfo.json found", formatted);

    Block granite =
        server.World.GetBlock(new AssetLocation("game:rock-granite"));
    Assert.IsNotNull(granite, "Expected game:rock-granite to load:\n" +
                                  server.Logger.FormatCapturedLogs());
  }
}
