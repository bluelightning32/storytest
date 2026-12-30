using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

using Vintagestory;
using Vintagestory.API.Common;

namespace Delightful.StoryTest;

/// <summary>
/// A single Vintage Story log entry captured in memory by
/// <see cref="TestLogger"/>.
/// </summary>
public readonly record struct LogEntry(EnumLogType LogType, string Message) {
  public override string ToString() => $"[{LogType}] {Message}";
}

/// <summary>
/// <para>Default in-memory <see cref="Logger"/> used by
/// <see cref="ServerOptions"/> and exposed via <c>TestServer.Logger</c>.</para>
///
/// <para>Captures all Vintage Story log messages in memory by default without
/// writing log files to disk or flooding test output. Tests can inspect
/// immutable snapshots via <see cref="Entries"/>, <see cref="Errors"/>, and
/// <see cref="Warnings"/>, disable in-memory capture via
/// <see cref="CaptureLogs"/>, forward logs to any test framework's output
/// writer via <see cref="EnableOutput"/>, or auto-detect a loaded test
/// framework's static <c>TestContext</c> via
/// <see cref="EnableTestContextLogging"/> (both with optional retroactive
/// replay of already-captured entries).</para>
/// </summary>
public class TestLogger : Logger {
  private static readonly Lock TestContextLock = new();
  private static Action<string> s_testContextWriter;

  private readonly Lock _lock = new();
  private readonly List<LogEntry> _entries = [];
  private bool _captureLogs = true;
  private Action<string> _outputWriter;

  /// <summary>
  /// Creates a <see cref="TestLogger"/> that captures log entries in memory
  /// without forwarding to an output writer.
  /// </summary>
  public TestLogger() : base("test", false, 0, 0) {
    // Discard the "test logger started." / "Game Version:" banner logged by
    // Logger's base constructor so a fresh TestLogger starts with zero entries.
    ClearCapturedLogs();
  }

  /// <summary>
  /// Controls whether incoming log entries are stored in memory in
  /// <see cref="Entries"/>. Defaults to <c>true</c>.
  /// </summary>
  public bool CaptureLogs {
    get {
      lock (_lock) { return _captureLogs; }
    }
    set {
      lock (_lock) { _captureLogs = value; }
    }
  }

  /// <summary>
  /// Returns <c>true</c> when incoming log entries are being forwarded to an
  /// output writer registered via <see cref="EnableOutput"/> or
  /// <see cref="EnableTestContextLogging"/>.
  /// </summary>
  public bool IsOutputEnabled {
    get {
      lock (_lock) { return _outputWriter != null; }
    }
  }

  /// <summary>
  /// Returns an immutable snapshot of all log entries captured so far.
  /// </summary>
  public ImmutableList<LogEntry> Entries {
    get {
      lock (_lock) { return [.._entries]; }
    }
  }

  /// <summary>
  /// Returns an immutable snapshot of all captured
  /// <see cref="EnumLogType.Error"/> and <see cref="EnumLogType.Fatal"/>
  /// messages.
  /// </summary>
  public ImmutableList<string> Errors {
    get {
      lock (_lock) {
        return
            [.._entries
                 .Where(e =>
                            e.LogType is EnumLogType.Error or EnumLogType.Fatal)
                 .Select(e => e.Message)];
      }
    }
  }

  /// <summary>
  /// Returns an immutable snapshot of all captured
  /// <see cref="EnumLogType.Warning"/> messages.
  /// </summary>
  public ImmutableList<string> Warnings {
    get {
      lock (_lock) {
        return [.._entries.Where(e => e.LogType == EnumLogType.Warning)
                    .Select(e => e.Message)];
      }
    }
  }

  /// <summary>
  /// Returns an immutable snapshot of all captured entries matching
  /// <paramref name="logType"/>.
  /// </summary>
  /// <param name="logType">Log severity to filter by.</param>
  public ImmutableList<LogEntry> GetEntries(EnumLogType logType) {
    lock (_lock) { return [.._entries.Where(e => e.LogType == logType)]; }
  }

  /// <summary>
  /// Formats all captured log entries into a single newline-delimited string,
  /// suitable for attaching to assertion failure messages.
  /// </summary>
  public string FormatCapturedLogs() {
    lock (_lock) {
      return string.Join(Environment.NewLine,
                         _entries.Select(e => e.ToString()));
    }
  }

  /// <summary>
  /// Clears all log entries currently stored in memory.
  /// </summary>
  public void ClearCapturedLogs() {
    lock (_lock) { _entries.Clear(); }
  }

  /// <summary>
  /// Enables forwarding formatted log entries to <paramref name="writeLine"/>
  /// (for example, MSTest's <c>TestContext.WriteLine</c>, xUnit's
  /// <c>ITestOutputHelper.WriteLine</c>, NUnit's
  /// <c>TestContext.Out.WriteLine</c>, or <c>Console.WriteLine</c>).
  /// </summary>
  /// <param name="writeLine">Callback invoked with each formatted log
  /// line.</param>
  /// <param name="replayCaptured">When <c>true</c>, immediately writes all
  /// previously captured entries to <paramref name="writeLine"/> before
  /// emitting new entries; when <c>false</c>, emits only new entries logged
  /// after this call.</param>
  public void EnableOutput(Action<string> writeLine, bool replayCaptured) {
    ArgumentNullException.ThrowIfNull(writeLine);

    List<LogEntry> toReplay = null;
    lock (_lock) {
      if (replayCaptured && _outputWriter != writeLine && _entries.Count > 0) {
        toReplay = [.._entries];
      }
      _outputWriter = writeLine;
    }

    if (toReplay != null) {
      foreach (LogEntry entry in toReplay) {
        WriteToOutput(writeLine, entry.LogType, entry.Message);
      }
    }
  }

  /// <summary>
  /// Convenience wrapper around <see cref="EnableOutput"/> that detects an
  /// active test framework's static <c>TestContext</c> at runtime without
  /// taking a compile-time dependency on any test framework.
  /// </summary>
  /// <remarks>
  /// Checks loaded assemblies in order for MSTest 3.8+/4
  /// (<c>Microsoft.VisualStudio.TestTools.UnitTesting.TestContext.Current</c>),
  /// NUnit 3/4 (<c>NUnit.Framework.TestContext.Out</c>), xUnit v3
  /// (<c>Xunit.TestContext.Current.TestOutputHelper</c>), and TUnit
  /// (<c>TUnit.Core.TestContext.Current</c>). Throws
  /// <see cref="InvalidOperationException"/> if none is loaded (for example,
  /// under xUnit v2 or older MSTest); use <see cref="EnableOutput"/> directly
  /// in those environments.
  /// </remarks>
  /// <param name="replayCaptured">When <c>true</c>, immediately writes all
  /// previously captured entries before emitting new entries; when
  /// <c>false</c>, emits only new entries logged after this call.</param>
  public void EnableTestContextLogging(bool replayCaptured) {
    EnableOutput(GetOrCreateTestContextWriter(), replayCaptured);
  }

  /// <summary>
  /// Stops forwarding new log entries to the registered output writer.
  /// </summary>
  public void DisableOutput() {
    lock (_lock) { _outputWriter = null; }
  }

  public override string getLogFile(EnumLogType logType) { return null; }

  public override bool printToConsole(EnumLogType logType) { return false; }

  public override bool printToDebugWindow(EnumLogType logType) { return false; }

  protected override void LogImpl(EnumLogType logType, string message,
                                  params object[] args) {
    string formatted =
        args?.Length > 0 ? string.Format(message, args) : message ?? "";
    Action<string> writer;
    lock (_lock) {
      if (_captureLogs) {
        _entries.Add(new LogEntry(logType, formatted));
      }
      writer = _outputWriter;
    }

    if (writer != null) {
      WriteToOutput(writer, logType, formatted);
    }
  }

  private void WriteToOutput(Action<string> writeLine, EnumLogType logType,
                             string message) {
    // FormatLogEntry(logType, format, params object[] args) passes
    // "<timestamp> [test <logType>] " + format through string.Format.
    // Passing "{0}" as the format string and passing the already-formatted
    // message directly as the single params argument prevents literal '{' or
    // '}' characters (such as JSON snippets) in message from throwing
    // FormatException.
    writeLine(FormatLogEntry(logType, "{0}", message));
  }

  private static Action<string> GetOrCreateTestContextWriter() {
    lock (TestContextLock) {
      s_testContextWriter ??= CreateTestContextWriter(FindLoadedType);
      return s_testContextWriter;
    }
  }

  internal static Action<string>
  CreateTestContextWriter(System.Func<string, Type> findType) {
    // Bind property getters and WriteLine methods via CreateDelegate once so
    // logging hundreds of lines avoids per-call reflection and argument arrays.

    // MSTest 3.8+/4: TestContext.Current?.WriteLine(string)
    Type msTestContext =
        findType("Microsoft.VisualStudio.TestTools.UnitTesting.TestContext");
    Action<string> writer = TryCreateDirectWriter(msTestContext);
    if (writer != null) {
      return writer;
    }

    // NUnit 3/4: TestContext.Out?.WriteLine(string)
    Type nunitContext = findType("NUnit.Framework.TestContext");
    if (nunitContext != null) {
      PropertyInfo outProp = nunitContext.GetProperty(
          "Out", BindingFlags.Public | BindingFlags.Static);
      MethodInfo getOut = outProp?.GetMethod;
      if (getOut != null &&
          typeof(TextWriter).IsAssignableFrom(outProp.PropertyType)) {
        System.Func<TextWriter> getWriter =
            getOut.CreateDelegate<System.Func<TextWriter>>();
        return line => getWriter()?.WriteLine(line);
      }
    }

    // xUnit v3: TestContext.Current?.TestOutputHelper?.WriteLine(string)
    Type xunitContext = findType("Xunit.TestContext");
    writer = TryCreateNestedWriter(xunitContext, "TestOutputHelper");
    if (writer != null) {
      return writer;
    }

    // TUnit: TestContext.Current?.OutputWriter?.WriteLine(string) or
    //        TestContext.Current?.Output?.WriteLine(string)
    Type tunitContext = findType("TUnit.Core.TestContext");
    writer = TryCreateNestedWriter(tunitContext, "OutputWriter") ??
             TryCreateNestedWriter(tunitContext, "Output");
    if (writer != null) {
      return writer;
    }

    throw new InvalidOperationException(
        "No supported test framework static TestContext is loaded " +
        "(checked MSTest 3.8+/4, NUnit 3/4, xUnit v3, and TUnit). " +
        "For xUnit v2, older MSTest versions, or other runners, call " +
        "TestLogger.EnableOutput(writeLine, replayCaptured) or " +
        "ServerOptions.LogTo(writeLine) directly.");
  }

  // Simulates: line => TestContext.Current?.WriteLine(line)
  // Looks up static Current and instance WriteLine(string), then invokes
  // BuildDirectWriter<TContext> once so the returned Action<string> calls
  // strongly typed delegates instead of reflection on every log line.
  private static Action<string> TryCreateDirectWriter(Type contextType) {
    PropertyInfo currentProp = contextType?.GetProperty(
        "Current", BindingFlags.Public | BindingFlags.Static);
    MethodInfo getCurrent = currentProp?.GetMethod;
    if (getCurrent == null || currentProp.PropertyType.IsValueType) {
      return null;
    }
    MethodInfo writeLine = currentProp.PropertyType.GetMethod(
        "WriteLine", BindingFlags.Public | BindingFlags.Instance, null,
        [typeof(string)], null);
    if (writeLine == null) {
      return null;
    }
    return (Action<string>)typeof(TestLogger)
        .GetMethod(nameof(BuildDirectWriter),
                   BindingFlags.NonPublic | BindingFlags.Static)
        .MakeGenericMethod(currentProp.PropertyType)
        .Invoke(null, [getCurrent, writeLine]);
  }

  // Simulates: line => TestContext.Current?.<outputProperty>?.WriteLine(line)
  // Looks up static Current, the instance <outputProperty> (such as
  // TestOutputHelper, OutputWriter, or Output), and WriteLine(string), then
  // invokes BuildNestedWriter<TContext, TOutput> once to bind typed delegates
  // without per-line reflection.
  private static Action<string> TryCreateNestedWriter(Type contextType,
                                                      string outputProperty) {
    PropertyInfo currentProp = contextType?.GetProperty(
        "Current", BindingFlags.Public | BindingFlags.Static);
    MethodInfo getCurrent = currentProp?.GetMethod;
    if (getCurrent == null || currentProp.PropertyType.IsValueType) {
      return null;
    }
    PropertyInfo outputProp = currentProp.PropertyType.GetProperty(
        outputProperty, BindingFlags.Public | BindingFlags.Instance);
    MethodInfo getOutput = outputProp?.GetMethod;
    if (getOutput == null || outputProp.PropertyType.IsValueType) {
      return null;
    }
    MethodInfo writeLine = outputProp.PropertyType.GetMethod(
        "WriteLine", BindingFlags.Public | BindingFlags.Instance, null,
        [typeof(string)], null);
    if (writeLine == null) {
      return null;
    }
    return (Action<string>)typeof(TestLogger)
        .GetMethod(nameof(BuildNestedWriter),
                   BindingFlags.NonPublic | BindingFlags.Static)
        .MakeGenericMethod(currentProp.PropertyType, outputProp.PropertyType)
        .Invoke(null, [getCurrent, getOutput, writeLine]);
  }

  // Called once via MakeGenericMethod because TContext is only known at
  // runtime, and CreateDelegate requires compile-time generic delegate types.
  // Returns the equivalent of: line => TestContext.Current?.WriteLine(line)
  private static Action<string>
  BuildDirectWriter<TContext>(MethodInfo getCurrent, MethodInfo writeLine)
      where TContext : class {
    System.Func<TContext> currentGetter =
        getCurrent.CreateDelegate<System.Func<TContext>>();
    Action<TContext, string> writer =
        writeLine.CreateDelegate<Action<TContext, string>>();
    return line => {
      TContext context = currentGetter();
      if (context != null) {
        writer(context, line);
      }
    };
  }

  // Called once via MakeGenericMethod because TContext and TOutput are only
  // known at runtime, and CreateDelegate requires compile-time generic delegate
  // types. Returns the equivalent of:
  // line => TestContext.Current?.<outputProperty>?.WriteLine(line)
  private static Action<string> BuildNestedWriter<TContext, TOutput>(
      MethodInfo getCurrent, MethodInfo getOutput, MethodInfo writeLine)
      where TContext : class
      where TOutput : class {
    System.Func<TContext> currentGetter =
        getCurrent.CreateDelegate<System.Func<TContext>>();
    System.Func<TContext, TOutput> outputGetter =
        getOutput.CreateDelegate<System.Func<TContext, TOutput>>();
    Action<TOutput, string> writer =
        writeLine.CreateDelegate<Action<TOutput, string>>();
    return line => {
      TContext context = currentGetter();
      TOutput output = context != null ? outputGetter(context) : null;
      if (output != null) {
        writer(output, line);
      }
    };
  }

  private static Type FindLoadedType(string fullTypeName) {
    foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies()) {
      Type type = assembly.GetType(fullTypeName, false);
      if (type != null) {
        return type;
      }
    }
    return null;
  }
}
