using System.Reflection;
using System.Threading;

using Vintagestory.Server;

namespace Delightful.StoryTest.Extensions;

public static class ServerThreadExtensions {
  extension(ServerThread thread) {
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
    /// <para>Pauses the thread.</para>
    ///
    /// <para>This blocks until the thread is fully paused.</para>
    /// </summary>
    /// <param name="pause">true to pause the thread, or false to
    /// unpause</param> <returns>true if the thread was previously
    /// running</returns>
    public bool SetPaused(bool pause) {
      bool prev = thread.ShouldPause;
      thread.ShouldPause = true;
      while (!thread.Paused) {
        Thread.Sleep(1);
      }
      return prev;
    }
  }
}