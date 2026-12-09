using Microsoft.VisualStudio.TestTools.UnitTesting;

using Vintagestory;
using Vintagestory.API.Common;

namespace Delightful.StoryTest;

public class TestContextLogger : Logger {
  public TestContextLogger() : base("test", false, 0, 0) {}

  public override string getLogFile(EnumLogType logType) { return null; }

  public override bool printToConsole(EnumLogType logType) { return false; }

  public override bool printToDebugWindow(EnumLogType logType) { return false; }

  protected override void LogImpl(EnumLogType logType, string message,
                                  params object[] args) {
#pragma warning disable MSTESTEXP
    TestContext context = TestContext.Current;
#pragma warning restore MSTESTEXP
    if (context == null) {
      return;
    }
    context.WriteLine(FormatLogEntry(logType, message, args));
  }
}