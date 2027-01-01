using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Drawing;
using System.IO;
using System.Linq;

using SkiaSharp;

using Vintagestory.API.MathTools;

namespace Delightful.StoryTest;

/// <summary>
/// Straight-alpha RGBA color read from a <see cref="RenderedDialog"/>.
/// </summary>
public readonly record struct RgbaColor(byte R, byte G, byte B, byte A) {
  /// <summary>
  /// Converts this color to a SkiaSharp <see cref="SKColor"/>.
  /// </summary>
  public SKColor ToSKColor() => new(R, G, B, A);

  /// <summary>
  /// Creates an <see cref="RgbaColor"/> from a SkiaSharp
  /// <see cref="SKColor"/>.
  /// </summary>
  public static RgbaColor FromSKColor(SKColor color) => new(color.Red,
                                                            color.Green,
                                                            color.Blue,
                                                            color.Alpha);

  /// <summary>
  /// Converts this color to a Vintage Story <see cref="VSColor"/>.
  /// </summary>
  public VSColor ToVSColor() => new(R, G, B, A);

  /// <summary>
  /// Creates an <see cref="RgbaColor"/> from a Vintage Story
  /// <see cref="VSColor"/>.
  /// </summary>
  public static RgbaColor FromVSColor(VSColor color) => new(color.R, color.G,
                                                            color.B, color.A);

  /// <summary>
  /// Converts this color to a <see cref="Color"/>.
  /// </summary>
  public Color ToDrawingColor() => Color.FromArgb(A, R, G, B);

  /// <summary>
  /// Creates an <see cref="RgbaColor"/> from a <see cref="Color"/>.
  /// </summary>
  public static RgbaColor
  FromDrawingColor(Color color) => new(color.R, color.G, color.B, color.A);
}

/// <summary>
/// Rendered snapshot of a Vintage Story <c>GuiDialog</c> captured from a
/// headless OpenGL framebuffer by <see cref="TestClient.RenderDialog"/>.
/// Backed by an immutable <see cref="SKImage"/>; dispose when finished to
/// release native image memory immediately.
/// </summary>
public class RenderedDialog : IDisposable {
  private readonly SKImage _image;
  private bool _disposed;

  /// <summary>
  /// Image width in pixels.
  /// </summary>
  public int Width {
    get {
      ObjectDisposedException.ThrowIf(_disposed, this);
      return _image.Width;
    }
  }

  /// <summary>
  /// Image height in pixels.
  /// </summary>
  public int Height {
    get {
      ObjectDisposedException.ThrowIf(_disposed, this);
      return _image.Height;
    }
  }

  /// <summary>
  /// Wraps <paramref name="image"/> in a disposable snapshot.
  /// </summary>
  /// <param name="image">Immutable image (for example, created via
  /// <c>SKBitmap.SetImmutable()</c> followed by <c>SKImage.FromBitmap</c>, or
  /// via <c>SKImage.FromPixelCopy</c>). This instance takes ownership and
  /// disposes <paramref name="image"/> in <see cref="Dispose"/>.</param>
  internal RenderedDialog(SKImage image) {
    ArgumentNullException.ThrowIfNull(image);
    _image = image;
  }

  /// <summary>
  /// Returns the pixel at (<paramref name="x"/>, <paramref name="y"/>) in
  /// top-down screen coordinates.
  /// </summary>
  /// <param name="x">Zero-based horizontal pixel coordinate.</param>
  /// <param name="y">Zero-based vertical pixel coordinate.</param>
  public RgbaColor GetPixel(int x, int y) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentOutOfRangeException.ThrowIfNegative(x);
    ArgumentOutOfRangeException.ThrowIfNegative(y);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
    using SKPixmap pixmap = _image.PeekPixels();
    SKColor color = pixmap.GetPixelColor(x, y);
    return RgbaColor.FromSKColor(color);
  }

  /// <summary>
  /// Returns the number of distinct RGBA colors present in the rendered image.
  /// </summary>
  /// <param name="ignoreTransparent">When <c>true</c>, excludes fully
  /// transparent pixels (<c>A == 0</c>).</param>
  public int CountDistinctColors(bool ignoreTransparent = true) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    HashSet<RgbaColor> distinct = [];
    using SKPixmap pixmap = _image.PeekPixels();
    int width = Width;
    int height = Height;
    for (int y = 0; y < height; y++) {
      for (int x = 0; x < width; x++) {
        SKColor color = pixmap.GetPixelColor(x, y);
        if (ignoreTransparent && color.Alpha == 0) {
          continue;
        }
        distinct.Add(RgbaColor.FromSKColor(color));
      }
    }
    return distinct.Count;
  }

  /// <summary>
  /// Returns all distinct colors present in the rendered image, sorted from
  /// most frequent to least frequent (breaking ties by <c>R</c>, <c>G</c>,
  /// <c>B</c>, <c>A</c> ascending).
  /// </summary>
  /// <param name="ignoreTransparent">When <c>true</c>, excludes fully
  /// transparent pixels (<c>A == 0</c>).</param>
  public ImmutableList<RgbaColor>
  GetMostCommonColors(bool ignoreTransparent = true) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    Dictionary<RgbaColor, int> counts = [];
    using SKPixmap pixmap = _image.PeekPixels();
    int width = Width;
    int height = Height;
    for (int y = 0; y < height; y++) {
      for (int x = 0; x < width; x++) {
        SKColor color = pixmap.GetPixelColor(x, y);
        if (ignoreTransparent && color.Alpha == 0) {
          continue;
        }
        RgbaColor rgba = RgbaColor.FromSKColor(color);
        counts[rgba] = counts.TryGetValue(rgba, out int count) ? count + 1 : 1;
      }
    }

    return [..counts.OrderByDescending(e => e.Value)
                .ThenBy(e => e.Key.R)
                .ThenBy(e => e.Key.G)
                .ThenBy(e => e.Key.B)
                .ThenBy(e => e.Key.A)
                .Select(e => e.Key)];
  }

  /// <summary>
  /// Encodes the rendered dialog as a PNG file and writes it to
  /// <paramref name="filePath"/>, creating parent directories if needed.
  /// </summary>
  /// <param name="filePath">Destination PNG file path.</param>
  public void SavePng(string filePath) {
    ObjectDisposedException.ThrowIf(_disposed, this);
    ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
    string dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
    if (!string.IsNullOrEmpty(dir)) {
      Directory.CreateDirectory(dir);
    }
    using SKData encoded = _image.Encode(SKEncodedImageFormat.Png, 100);
    using FileStream stream = File.Create(filePath);
    encoded.SaveTo(stream);
  }

  /// <summary>
  /// Releases the underlying <see cref="SKImage"/>.
  /// </summary>
  public void Dispose() {
    if (_disposed) {
      return;
    }
    _disposed = true;
    _image.Dispose();
    GC.SuppressFinalize(this);
  }
}
