using System.Reflection;
using System.Threading;

using Vintagestory.Server;

namespace Delightful.StoryTest.Extensions;

public static class ServerThreadExtensions {
  extension(ServerThread thread) {
    public string ThreadName {
      get {
        FieldInfo fieldInfo =
            typeof(ServerThread)
                .GetField("threadName",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        return (string)fieldInfo.GetValue(thread);
      }
    }

    public bool Paused {
      get {
        FieldInfo fieldInfo =
            typeof(ServerThread)
                .GetField("paused",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        return (bool)fieldInfo.GetValue(thread);
      }
    }

    /// <summary>
    /// <para>Pauses or unpauses the thread.</para>
    ///
    /// <para>When pausing, this blocks until the thread is fully paused.</para>
    /// </summary>
    /// <param name="pause">true to pause the thread, or false to
    /// unpause</param>
    /// <returns>true if the thread was previously paused</returns>
    public bool SetPaused(bool pause) {
      bool prev = thread.ShouldPause;
      thread.ShouldPause = pause;
      if (pause) {
        while (!thread.Paused) {
          Thread.Sleep(1);
        }
      }
      return prev;
    }
  }
}