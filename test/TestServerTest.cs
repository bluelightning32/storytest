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
}
