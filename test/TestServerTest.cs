using System.Diagnostics;

namespace Delightful.StoryTest.Test;

[TestClass]
public class TestServerTest {
  [TestMethod]
  public void RepeatedServerCreationDoesNotLeakThreads() {
    // Warm up .NET thread pool and Vintage Story statics first.
    using (TestServer warmup = new()) {}
    int baselineThreads = Process.GetCurrentProcess().Threads.Count;

    for (int i = 0; i < 5; ++i) {
      using TestServer server = new();
      Assert.IsNotNull(server.World);
    }

    int finalThreads = Process.GetCurrentProcess().Threads.Count;
    // Previously each TestServer leaked ~9 threads (~45 across 5 iterations).
    // Allow small slack for .NET ThreadPool workers.
    Assert.IsLessThanOrEqualTo(
        baselineThreads + 8, finalThreads,
        $"Thread count grew from {baselineThreads} to {finalThreads} across 5 server launches.");
  }

  [TestMethod]
  public void DisposingOneServerDoesNotStopAnotherConcurrentServersThreads() {
    using TestServer first = new();
    using TestServer second = new();

    Assert.IsNotEmpty(first.Server.Serverthreads);
    Assert.IsNotEmpty(second.Server.Serverthreads);
    Assert.IsTrue(second.Server.Serverthreads.All(t => t.IsAlive));

    first.Dispose();
    // Give second's 1 ms ServerThread loops time to notice any global stop
    // flag if one had been mutated.
    Thread.Sleep(25);

    Assert.IsTrue(first.Server.Serverthreads.All(t => !t.IsAlive));
    Assert.IsTrue(second.Server.Serverthreads.All(t => t.IsAlive));

    second.Dispose();
    Assert.IsTrue(second.Server.Serverthreads.All(t => !t.IsAlive));
  }

  [TestMethod]
  public void
  StepTicksAdvancesElapsedMillisecondsFiresListenersAndDrainsMainTasks() {
    using TestServer server = new();
    Assert.IsFalse(server.Server.totalUnpausedTime.IsRunning);
    long startMs = server.Server.ElapsedMilliseconds;
    int tickCount = 0;
    bool delayedRan = false;
    bool mainTaskRan = false;

    // EventManager checks strict '>' (elapsedMs - last > interval), so a 90 ms
    // interval fires on every 100 ms step.
    server.Api.Event.RegisterGameTickListener((float _) => tickCount++, 90);
    server.Api.Event.RegisterCallback((float _) => delayedRan = true, 250);
    server.Api.Event.EnqueueMainThreadTask(() => mainTaskRan = true,
                                           "stepticks-test");

    server.StepTicks(2, 100);
    Assert.AreEqual(2, tickCount);
    Assert.IsTrue(mainTaskRan);
    Assert.IsFalse(delayedRan);
    Assert.AreEqual(200, server.Server.ElapsedMilliseconds - startMs);

    server.StepTicks(1, 100);
    Assert.AreEqual(3, tickCount);
    Assert.IsTrue(delayedRan);
    Assert.AreEqual(300, server.Server.ElapsedMilliseconds - startMs);

    // Default overload advances 50 ms per tick (2 ticks = 100 ms > 90 ms).
    long beforeDefaultStep = server.Server.ElapsedMilliseconds;
    server.StepTicks(2);
    Assert.AreEqual(100, server.Server.ElapsedMilliseconds - beforeDefaultStep);
    Assert.AreEqual(4, tickCount);

    Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                                                          server.StepTicks(-1));
    Assert.ThrowsExactly<ArgumentOutOfRangeException>(
        () => server.StepTicks(1, -1));
  }
}
