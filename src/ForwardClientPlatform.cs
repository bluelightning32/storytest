using System;
using System.Collections.Generic;

using Cairo;

using Delightful.StoryTest.Extensions;

using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;

using SkiaSharp;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Base forwarding wrapper around Vintage Story's sealed
/// <see cref="ClientPlatformWindows"/> (which StoryTest cannot subclass
/// directly), forwarding every <see cref="ClientPlatformAbstract"/> member to
/// <see cref="Real"/> so subclasses such as <see cref="FakeClientPlatform"/>
/// override only the narrow hooks incompatible with headless tests.</para>
///
/// <para>Mirrors <see cref="ForwardServerSystem"/>'s forwarding wrapper
/// pattern.</para>
/// </summary>
internal class ForwardClientPlatform : ClientPlatformAbstract {
  internal readonly ClientPlatformWindows Real;

  public ForwardClientPlatform(ClientPlatformWindows real) {
    ArgumentNullException.ThrowIfNull(real);
    Real = real;
    UseSSBOs = real.UseSSBOs;
    DoPostProcessingEffects = real.DoPostProcessingEffects;
    MaxFps = real.MaxFps;
    IsShuttingDown = real.IsShuttingDown;
    XPlatInterface = real.XPlatInterface;
    Real.WindowResized += TriggerWindowResized;
  }

  public override Size2i ScreenSize => Real.ScreenSize;
  public override Size2i WindowSize => Real.WindowSize;
  public override Size2i FramebufferSize => Real.FramebufferSize;
  public override ShaderProgramMinimalGui MinimalGuiShader =>
      Real.MinimalGuiShader;
  public override bool IsFocused => Real.IsFocused;
  public override bool DebugDrawCalls {
    get => Real.DebugDrawCalls;
    set => Real.DebugDrawCalls = value;
  }
  public override bool GlDebugMode {
    get => Real.GlDebugMode;
    set => Real.GlDebugMode = value;
  }
  public override bool GlErrorChecking {
    get => Real.GlErrorChecking;
    set => Real.GlErrorChecking = value;
  }
  public override AssetManager AssetManager => Real.AssetManager;
  public override ILogger Logger => Real.Logger;
  public override int CpuCoreCount => Real.CpuCoreCount;
  public override EnumWindowBorder WindowBorder {
    get => Real.WindowBorder;
    set => Real.WindowBorder = value;
  }
  public override long EllapsedMs => Real.EllapsedMs;
  public override bool MouseGrabbed {
    get => Real.MouseGrabbed;
    set => Real.MouseGrabbed = value;
  }
  public override string CurrentMouseCursor {
    get => Real.CurrentMouseCursor;
  protected
    set => Real.MutableCurrentMouseCursor = value;
  }
  public override float MasterSoundLevel {
    get => Real.MasterSoundLevel;
    set => Real.MasterSoundLevel = value;
  }
  public override bool GlScissorFlagEnabled => Real.GlScissorFlagEnabled;
  public override IList<string> AvailableAudioDevices =>
      Real.AvailableAudioDevices;
  public override string CurrentAudioDevice {
    get => Real.CurrentAudioDevice;
    set => Real.CurrentAudioDevice = value;
  }
  public override DefaultShaderUniforms ShaderUniforms {
    get => Real.ShaderUniforms;
    set => Real.ShaderUniforms = value;
  }
  public override List<FrameBufferRef> FrameBuffers => Real.FrameBuffers;
  public override FrameBufferRef CurrentFrameBuffer {
    get => Real.CurrentFrameBuffer;
    set => Real.CurrentFrameBuffer = value;
  }
  public override bool IsServerRunning {
    get => Real.IsServerRunning;
    set => Real.IsServerRunning = value;
  }
  public override bool IsGamePaused => Real.IsGamePaused;

  public override void
  ToggleOffscreenBuffer(bool enable) => Real.ToggleOffscreenBuffer(enable);
  public override void RegisterOnFocusChange(OnFocusChanged handler) =>
      Real.RegisterOnFocusChange(handler);
  public override void
  CheckGlError(string errmsg = null) => Real.CheckGlError(errmsg);
  public override void
  CheckGlErrorAlways(string errmsg = null) => Real.CheckGlErrorAlways(errmsg);
  public override string GlGetError() => Real.GlGetError();
  public override string GetGraphicCardInfos() => Real.GetGraphicCardInfos();
  public override string GetFrameworkInfos() => Real.GetFrameworkInfos();
  public override bool IsExitAvailable() => Real.IsExitAvailable();
  public override void SetWindowClosedHandler(ActionBoolReturn handler) =>
      Real.SetWindowClosedHandler(handler);
  public override void
  SetFrameHandler(NewFrameHandler handler) => Real.SetFrameHandler(handler);
  public override void SetFileDropHandler(Action<string> handler) =>
      Real.SetFileDropHandler(handler);
  public override void RegisterKeyboardEvent(KeyEventHandler handler) =>
      Real.RegisterKeyboardEvent(handler);
  public override void RegisterMouseEvent(MouseEventHandler handler) =>
      Real.RegisterMouseEvent(handler);

  public override BitmapRef CreateBitmapFromPng(IAsset asset) =>
      Real.CreateBitmapFromPng(asset);
  public override BitmapRef CreateBitmapFromPixels(int[] pixels, int width,
                                                   int height) =>
      Real.CreateBitmapFromPixels(pixels, width, height);
  public override BitmapRef CreateBitmapFromPng(byte[] data) =>
      Real.CreateBitmapFromPng(data);
  public override BitmapRef CreateBitmapFromPng(byte[] data, int dataLength) =>
      Real.CreateBitmapFromPng(data, dataLength);
  public override BitmapRef CreateBitmap(int width, int height) =>
      Real.CreateBitmap(width, height);
  public override void SetBitmapPixelsArgb(BitmapRef bmp, int[] pixels) =>
      Real.SetBitmapPixelsArgb(bmp, pixels);
  public override
      string SaveScreenshot(string path = null, string filename = null,
                            bool withAlpha = false, bool flip = false,
                            string metaDataStr = null) =>
          Real.SaveScreenshot(path, filename, withAlpha, flip, metaDataStr);
  public override BitmapRef GrabScreenshot(bool withAlpha = false,
                                           bool scale = false) =>
      Real.GrabScreenshot(withAlpha, scale);
  public override BitmapRef GrabScreenshot(int width, int height,
                                           bool scaleScreenshot, bool flip,
                                           bool withAlpha = false) =>
      Real.GrabScreenshot(width, height, scaleScreenshot, flip, withAlpha);
  public override IAviWriter CreateAviWriter(float framerate, string codec) =>
      Real.CreateAviWriter(framerate, codec);
  public override
      AvailableCodec[] GetAvailableCodecs() => Real.GetAvailableCodecs();

  public override void SetVSync(bool enabled) => Real.SetVSync(enabled);
  public override void
  SetDirectMouseMode(bool enabled) => Real.SetDirectMouseMode(enabled);
  public override string GetGameVersion() => Real.GetGameVersion();
  public override void
  WindowExit(string reason, EnumExitMode mode) => Real.WindowExit(reason, mode);
  public override void WindowFocus() => Real.WindowFocus();
  public override void
  SetTitle(string applicationname) => Real.SetTitle(applicationname);
  public override void
  AddOnCrash(OnCrashHandler handler) => Real.AddOnCrash(handler);
  public override void ClearOnCrash() => Real.ClearOnCrash();
  public override WindowState GetWindowState() => Real.GetWindowState();
  public override void
  SetWindowState(WindowState value) => Real.SetWindowState(value);
  public override void ToggleFullscreen(bool on) => Real.ToggleFullscreen(on);
  public override bool IsFullscreen() => Real.IsFullscreen();
  public override void
  SetWindowAttribute(WindowAttribute attribute,
                     bool value) => Real.SetWindowAttribute(attribute, value);
  public override void
  ThreadSpinWait(int iterations) => Real.ThreadSpinWait(iterations);
  public override void LoadAssets() => Real.LoadAssets();
  public override int GenSampler(bool linear) => Real.GenSampler(linear);
  public override bool LoadMouseCursor(string cursorCode, int hotx, int hoty,
                                       BitmapRef bmp) =>
      Real.LoadMouseCursor(cursorCode, hotx, hoty, bmp);
  public override void UseMouseCursor(string cursorCode,
                                      bool forceUpdate = false) =>
      Real.UseMouseCursor(cursorCode, forceUpdate);
  public override MouseEvent CreateMouseEvent(EnumMouseButton button) =>
      Real.CreateMouseEvent(button);
  public override void RestoreWindowCursor() => Real.RestoreWindowCursor();
  public override void
  SetWindowSize(int width, int height) => Real.SetWindowSize(width, height);

  public override
      AudioData CreateAudioData(IAsset asset) => Real.CreateAudioData(asset);
  public override ILoadedSound CreateAudio(SoundParams sound, AudioData data) =>
      Real.CreateAudio(sound, data);
  public override ILoadedSound CreateAudio(SoundParams sound, AudioData data,
                                           ClientMain game) =>
      Real.CreateAudio(sound, data, game);
  public override void UpdateAudioListener(float posX, float posY, float posZ,
                                           float orientX, float orientY,
                                           float orientZ) =>
      Real.UpdateAudioListener(posX, posY, posZ, orientX, orientY, orientZ);
  public override void
  AddAudioSettingsWatchers() => Real.AddAudioSettingsWatchers();

  public override
      string GetGLShaderVersionString() => Real.GetGLShaderVersionString();
  public override void GLWireframes(bool toggle) => Real.GLWireframes(toggle);
  public override void GlViewport(int x, int y, int width,
                                  int height) => Real.GlViewport(x, y, width,
                                                                 height);
  public override void GlScissor(int x, int y, int width,
                                 int height) => Real.GlScissor(x, y, width,
                                                               height);
  public override void GlScissorFlag(bool enable) => Real.GlScissorFlag(enable);
  public override void GlDisableDepthTest() => Real.GlDisableDepthTest();
  public override void GlClearColorRgbaf(float r, float g, float b, float a) =>
      Real.GlClearColorRgbaf(r, g, b, a);
  public override void GlEnableDepthTest() => Real.GlEnableDepthTest();
  public override void GlDisableCullFace() => Real.GlDisableCullFace();
  public override void GlEnableCullFace() => Real.GlEnableCullFace();
  public override void GlClearDepthBuffer() => Real.GlClearDepthBuffer();
  public override void
  GlGenerateTex2DMipmaps() => Real.GlGenerateTex2DMipmaps();
  public override void GLLineWidth(float width) => Real.GLLineWidth(width);
  public override void SmoothLines(bool on) => Real.SmoothLines(on);
  public override void GlDepthMask(bool flag) => Real.GlDepthMask(flag);
  public override void
  GlDepthFunc(EnumDepthFunction depthFunc) => Real.GlDepthFunc(depthFunc);
  public override void GlCullFaceBack() => Real.GlCullFaceBack();
  public override void GlCullFaceFront() => Real.GlCullFaceFront();
  public override void
  GlToggleBlend(bool on, EnumBlendMode blendMode = EnumBlendMode.Standard) =>
      Real.GlToggleBlend(on, blendMode);
  public override void GlEnableStencilTest() => Real.GlEnableStencilTest();
  public override void GlDisableStencilTest() => Real.GlDisableStencilTest();
  public override void GlStencilMask(int mask) => Real.GlStencilMask(mask);
  public override void GlStencilFunc(int func, int refVal, int mask) =>
      Real.GlStencilFunc(func, refVal, mask);
  public override void GlStencilOp(int sfail, int dpfail, int dppass) =>
      Real.GlStencilOp(sfail, dpfail, dppass);
  public override void GlColorMask(bool r, bool g, bool b,
                                   bool a) => Real.GlColorMask(r, g, b, a);
  public override void GlClearStencil() => Real.GlClearStencil();

  public override void UpdateMesh(MeshRef meshRef, MeshData updatedata) =>
      Real.UpdateMesh(meshRef, updatedata);
  public override void UpdateSSBOMesh(MeshRef meshRef, MeshData updatedata) =>
      Real.UpdateSSBOMesh(meshRef, updatedata);
  public override MeshRef UploadMesh(MeshData data) => Real.UploadMesh(data);
  public override MeshRef AllocateEmptyMesh(
      int xyzSize, int normalsSize, int uvSize, int rgbaSize, int flagsSize,
      int indicesSize, CustomMeshDataPartFloat customFloats,
      CustomMeshDataPartShort customShorts, CustomMeshDataPartByte customBytes,
      CustomMeshDataPartInt customInts,
      EnumDrawMode drawMode = EnumDrawMode.Triangles, bool staticDraw = true) =>
      Real.AllocateEmptyMesh(xyzSize, normalsSize, uvSize, rgbaSize, flagsSize,
                             indicesSize, customFloats, customShorts,
                             customBytes, customInts, drawMode, staticDraw);
  public override MeshRef AllocateEmptySSBOMesh(
      int xyzSize, int normalsSize, int uvSize, int rgbaSize, int flagsSize,
      int indicesSize, CustomMeshDataPartFloat customFloats,
      CustomMeshDataPartShort customShorts, CustomMeshDataPartByte customBytes,
      CustomMeshDataPartInt customInts,
      EnumDrawMode drawMode = EnumDrawMode.Triangles, bool staticDraw = true) =>
      Real.AllocateEmptySSBOMesh(xyzSize, normalsSize, uvSize, rgbaSize,
                                 flagsSize, indicesSize, customFloats,
                                 customShorts, customBytes, customInts,
                                 drawMode, staticDraw);
  public override UBORef CreateUBO(int shaderProgramId, int bindingPoint,
                                   string blockName,
                                   int size) => Real.CreateUBO(shaderProgramId,
                                                               bindingPoint,
                                                               blockName, size);
  public override void RenderMesh(MeshRef vao) => Real.RenderMesh(vao);
  public override void RenderMesh(MeshRef meshRef, int[] indicesStarts,
                                  int[] indicesSizes, int groupCount) =>
      Real.RenderMesh(meshRef, indicesStarts, indicesSizes, groupCount);
  public override void RenderMesh(
      MeshRef meshRef, int[] indicesStarts, int[] indicesSizes, int groupCount,
      bool useSSBOs) => Real.RenderMesh(meshRef, indicesStarts, indicesSizes,
                                        groupCount, useSSBOs);
  public override void DeleteMesh(MeshRef vao) => Real.DeleteMesh(vao);
  public override void RenderMeshInstanced(MeshRef meshRef, int quantity = 1) =>
      Real.RenderMeshInstanced(meshRef, quantity);

  public override void GLDeleteTexture(int id) => Real.GLDeleteTexture(id);
  public override int GlGetMaxTextureSize() => Real.GlGetMaxTextureSize();
  public override void
  BindTexture2d(int texture) => Real.BindTexture2d(texture);
  public override void
  BindTextureCubeMap(int texture) => Real.BindTextureCubeMap(texture);
  public override void UnBindTextureCubeMap() => Real.UnBindTextureCubeMap();
  public override void
  LoadOrUpdateTextureFromBgra(int[] rgbaPixels, bool linearMag, int clampMode,
                              ref LoadedTexture intoTexture) =>
      Real.LoadOrUpdateTextureFromBgra(rgbaPixels, linearMag, clampMode,
                                       ref intoTexture);
  public override void
  LoadOrUpdateTextureFromRgba(int[] rgbaPixels, bool linearMag, int clampMode,
                              ref LoadedTexture intoTexture) =>
      Real.LoadOrUpdateTextureFromRgba(rgbaPixels, linearMag, clampMode,
                                       ref intoTexture);
  public override void
  LoadOrUpdateTextureFromBgra_DeferMipMap(int[] rgbaPixels, bool linearMag,
                                          int clampMode,
                                          ref LoadedTexture intoTexture) =>
      Real.LoadOrUpdateTextureFromBgra_DeferMipMap(rgbaPixels, linearMag,
                                                   clampMode, ref intoTexture);
  public override void LoadIntoTexture(IBitmap srcBmp, int targetTexture,
                                       int destX, int destY,
                                       bool generateMipmaps = false) =>
      Real.LoadIntoTexture(srcBmp, targetTexture, destX, destY,
                           generateMipmaps);
  public override void
  BuildMipMaps(int textureId) => Real.BuildMipMaps(textureId);
  public override int LoadTexture(SKBitmap skBitmap, bool linearMag = false,
                                  int clampMode = 0,
                                  bool generateMipmaps = false) =>
      Real.LoadTexture(skBitmap, linearMag, clampMode, generateMipmaps);
  public override int LoadTexture(IBitmap bmp, bool linearMag = false,
                                  int clampMode = 0,
                                  bool generateMipmaps = false) =>
      Real.LoadTexture(bmp, linearMag, clampMode, generateMipmaps);
  public override int
      Load3DTextureCube(BitmapRef[] bmps) => Real.Load3DTextureCube(bmps);
  public override int LoadCairoTexture(ImageSurface surface, bool linearMag) =>
      Real.LoadCairoTexture(surface, linearMag);
  public override void
  LoadOrUpdateCairoTexture(ImageSurface surface, bool linearMag,
                           ref LoadedTexture intoTexture) =>
      Real.LoadOrUpdateCairoTexture(surface, linearMag, ref intoTexture);
  public override void
  GenTexture(RawTexture texture) => Real.GenTexture(texture);

  public override int GetUniformLocation(ShaderProgram program, string name) =>
      Real.GetUniformLocation(program, name);
  public override bool
  CompileShader(Shader shader) => Real.CompileShader(shader);
  public override bool CreateShaderProgram(ShaderProgram shaderprogram) =>
      Real.CreateShaderProgram(shaderprogram);

  public override void ClearFrameBuffer(EnumFrameBuffer framebuffer) =>
      Real.ClearFrameBuffer(framebuffer);
  public override void ClearFrameBuffer(FrameBufferRef framebuffer,
                                        float[] clearColor,
                                        bool clearDepthBuffer = true,
                                        bool clearColorBuffers = true) =>
      Real.ClearFrameBuffer(framebuffer, clearColor, clearDepthBuffer,
                            clearColorBuffers);
  public override void LoadFrameBuffer(EnumFrameBuffer framebuffer) =>
      Real.LoadFrameBuffer(framebuffer);
  public override void UnloadFrameBuffer(EnumFrameBuffer framebuffer) =>
      Real.UnloadFrameBuffer(framebuffer);
  public override void RebuildFrameBuffers() => Real.RebuildFrameBuffers();
  public override FrameBufferRef CreateFramebuffer(
      FramebufferAttrs framebuffer) => Real.CreateFramebuffer(framebuffer);
  public override void DisposeFrameBuffer(FrameBufferRef frameBuffer,
                                          bool disposeTextures = true) =>
      Real.DisposeFrameBuffer(frameBuffer, disposeTextures);
  public override void ClearFrameBuffer(FrameBufferRef frameBuffer,
                                        bool clearDepth = true) =>
      Real.ClearFrameBuffer(frameBuffer, clearDepth);
  public override void LoadFrameBuffer(FrameBufferRef frameBuffer,
                                       int textureId) =>
      Real.LoadFrameBuffer(frameBuffer, textureId);
  public override void UnloadFrameBuffer(FrameBufferRef frameBuffer) =>
      Real.UnloadFrameBuffer(frameBuffer);
  public override void
  MergeTransparentRenderPass() => Real.MergeTransparentRenderPass();
  public override void RenderPostprocessingEffects(float[] projectMatrix) =>
      Real.RenderPostprocessingEffects(projectMatrix);
  public override void
  RenderFinalComposition() => Real.RenderFinalComposition();
  public override void BlitPrimaryToDefault() => Real.BlitPrimaryToDefault();

  public override void StartSinglePlayerServer(StartServerArgs serverargs) =>
      Real.StartSinglePlayerServer(serverargs);
  public override void ExitSinglePlayerServer(EnumExitMode exitMode) =>
      Real.ExitSinglePlayerServer(exitMode);
  public override bool
  IsLoadedSinglePlayerServer() => Real.IsLoadedSinglePlayerServer();
  public override void
  SetGamePausedState(bool paused) => Real.SetGamePausedState(paused);
  public override void
  ResetGamePauseAndUptimeState() => Real.ResetGamePauseAndUptimeState();
  public override DummyNetwork[] GetSinglePlayerServerNetwork() =>
      Real.GetSinglePlayerServerNetwork();
}
