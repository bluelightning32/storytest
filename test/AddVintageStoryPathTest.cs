using Cairo;

using OpenTK.Windowing.GraphicsLibraryFramework;

using SkiaSharp;

namespace Delightful.StoryTest.Test;

[TestClass]
public class AddVintageStoryPathTest {
  [ClassInitialize]
  public static void Init(TestContext _) {
    // Ensure storytest.dll is loaded so AddVintageStoryPath's
    // [ModuleInitializer] has registered its native library resolvers even when
    // this test class runs in isolation.
    Assert.IsNotNull(AddVintageStoryPath.GetValidatedVintageStoryPath());
  }

  [TestMethod]
  public void ResolvesSkiaSharpNativeLibraryFromVintageStory() {
    using SKBitmap bitmap = new(4, 4);
    Assert.AreEqual(4, bitmap.Width);
    Assert.AreEqual(4, bitmap.Height);
  }

  [TestMethod]
  public void ResolvesCairoNativeLibrary() {
    using ImageSurface surface = new(Format.Argb32, 4, 4);
    using Context ctx = new(surface);
    ctx.SetSourceRGBA(1, 0, 0, 1);
    ctx.Paint();
    Assert.AreEqual(4, surface.Width);
    Assert.AreEqual(4, surface.Height);
  }

  [TestMethod]
  public void ResolvesBundledGlfwNativeLibrary() {
    GLFW.GetVersion(out int major, out int minor, out int revision);
    Assert.AreEqual(3, major);
    Assert.IsGreaterThanOrEqualTo(4, minor);
    Assert.IsGreaterThanOrEqualTo(0, revision);
  }
}
