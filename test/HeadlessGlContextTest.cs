using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace Delightful.StoryTest.Test;

[TestClass]
public class HeadlessGlContextTest {
  [TestMethod]
  public void ClearsDefaultFramebufferAndReadsBackExpectedPixels() {
    using HeadlessGlContext gl = new(64, 32);
    Assert.IsNotNull(gl.Window);
    Assert.AreEqual(new Vector2i(64, 32), gl.Window.ClientSize);
    Assert.IsTrue(gl.Window.IsFocused);

    AssertDefaultFramebufferClearsAndReadsBack(gl, 64, 32, 64, 128, 192, 255);
  }

  [TestMethod]
  public void SupportsSequentialContextsAndRejectsUseAfterDispose() {
    HeadlessGlContext first = new(32, 32);
    first.Dispose();
    first.Dispose();
    Assert.ThrowsExactly<ObjectDisposedException>(() => first.MakeCurrent());

    using HeadlessGlContext second = new(48, 24);
    Assert.AreEqual(new Vector2i(48, 24), second.Window.ClientSize);
    AssertDefaultFramebufferClearsAndReadsBack(second, 48, 24, 32, 160, 224,
                                               255);
  }

  [TestMethod]
  public void RejectsNonPositiveDimensions() {
    Assert.ThrowsExactly<ArgumentOutOfRangeException>(
        () => new HeadlessGlContext(0, 32));
    Assert.ThrowsExactly<ArgumentOutOfRangeException>(
        () => new HeadlessGlContext(32, -1));
  }

  private static void
  AssertDefaultFramebufferClearsAndReadsBack(HeadlessGlContext gl, int width,
                                             int height, byte r, byte g, byte b,
                                             byte a) {
    // Bind this context and fill the entire default framebuffer (0) with the
    // requested RGBA color.
    gl.MakeCurrent();
    GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    GL.Viewport(0, 0, width, height);
    GL.ClearColor(r / 255f, g / 255f, b / 255f, a / 255f);
    GL.Clear(ClearBufferMask.ColorBufferBit);
    GL.Finish();

    // Read back a single pixel from the buffer and verify no OpenGL error
    // occurred and the color matches what we cleared to.
    byte[] pixel = new byte[4];
    GL.ReadPixels(5, 5, 1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
    Assert.AreEqual(ErrorCode.NoError, GL.GetError());
    Assert.AreSequenceEqual(new byte[] { r, g, b, a }, pixel);
  }
}
