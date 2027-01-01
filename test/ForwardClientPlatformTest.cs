using Delightful.StoryTest.Extensions;

using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Test;

[TestClass]
public class ForwardClientPlatformTest {
  [TestMethod]
  public void
  ForwardsPlatformPropertiesAndAdvancesElapsedTimeDeterministically() {
    using HeadlessGlContext gl = new(64, 32);
    TestLogger logger = new();
    ClientPlatformWindows real = new(null);
    real.ConfigureForHeadless(logger, new Size2i(64, 32), gl.Window);
    CursorTestableForwardClientPlatform platform = new(real);

    Assert.AreSame(logger, platform.Logger);
    Assert.AreEqual(64, platform.WindowSize.Width);
    Assert.AreEqual(32, platform.WindowSize.Height);
    Assert.AreEqual(64, platform.ScreenSize.Width);
    Assert.AreEqual(32, platform.ScreenSize.Height);
    Assert.IsTrue(platform.IsFocused);
    Assert.IsTrue(platform.MouseGrabbed);
    Assert.IsNotNull(platform.FrameBuffers);

    platform.SetCursor("linkselect");
    Assert.AreEqual("linkselect", real.CurrentMouseCursor);
    Assert.AreEqual("linkselect", platform.CurrentMouseCursor);

    Assert.AreEqual(0, platform.EllapsedMs);
    real.UptimeStopwatch.AdvanceMilliseconds(250);
    Assert.AreEqual(250, platform.EllapsedMs);

    int resizedWidth = 0;
    int resizedHeight = 0;
    platform.WindowResized += (w, h) => {
      resizedWidth = w;
      resizedHeight = h;
    };
    real.TriggerWindowResized(128, 96);
    Assert.AreEqual(128, resizedWidth);
    Assert.AreEqual(96, resizedHeight);

    gl.MakeCurrent();
    Assert.IsGreaterThan(0, platform.GlGetMaxTextureSize());
  }

  private class CursorTestableForwardClientPlatform(ClientPlatformWindows real)
      : ForwardClientPlatform
  (real) {
    public void SetCursor(string cursor) => CurrentMouseCursor = cursor;
  }
}
