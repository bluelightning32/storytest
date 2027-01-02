using System;
using System.Collections.Generic;

using Delightful.StoryTest.Extensions;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest;

/// <summary>
/// <para>Replaces Vintage Story's sealed <see cref="ClientPlatformWindows"/>
/// (via <see cref="ForwardClientPlatform"/>) so <c>TestClient</c> can reuse the
/// real OpenGL, SkiaSharp, Cairo, shader, texture, mesh, and framebuffer
/// implementation while stubbing OpenAL audio creation to return
/// <see cref="NoopLoadedSound"/> and guarding
/// <c>AddOnCrash</c>/<c>ClearOnCrash</c>/<c>GetAvailableCodecs</c> when
/// <c>crashreporter</c> or <c>XPlatInterface</c> is <c>null</c>.</para>
/// </summary>
internal class FakeClientPlatform(ClientPlatformWindows real)
    : ForwardClientPlatform
(real) {
  // Keep OpenAL uninitialized in headless tests.
  public override float MasterSoundLevel { get; set; }
  // Keep OpenAL uninitialized in headless tests.
  public override IList<string> AvailableAudioDevices => [];
  // Keep OpenAL uninitialized in headless tests.
  public override string CurrentAudioDevice {
    get => null;
    set {}
  }

  /// <summary>
  /// Simulates <see cref="ClientPlatformWindows.Start()"/> (not declared on
  /// <see cref="ClientPlatformAbstract"/>) by allocating default framebuffers
  /// via <see cref="ClientPlatformWindows.SetupDefaultFrameBuffers()"/> without
  /// subscribing the 14 <c>NativeWindow</c> input/render events or compiling
  /// <c>ShaderProgramMinimalGui</c>. Call after resetting
  /// <see cref="ClientSettings"/> so <c>IsNewSettingsFile</c> is <c>false</c>
  /// and windows wider than 1920 px are not clamped to <c>SSAA = 0.5f</c>.
  /// </summary>
  internal void Start() {
    Real.MutableFrameBuffers = Real.SetupDefaultFrameBuffers();
  }

  // XPlatInterface is skipped when ClientPlatformWindows is constructed with
  // logger: null to avoid probing X11/Wayland on headless Linux.
  public override AvailableCodec[] GetAvailableCodecs() =>
      Real.XPlatInterface != null ? base.GetAvailableCodecs() : [];

  // crashreporter is only assigned later by ClientProgram.Main.
  public override void AddOnCrash(OnCrashHandler handler) {
    if (Real.crashreporter != null) {
      base.AddOnCrash(handler);
    }
  }

  // crashreporter is only assigned later by ClientProgram.Main.
  public override void ClearOnCrash() {
    if (Real.crashreporter != null) {
      base.ClearOnCrash();
    }
  }

  // Audio overrides: keep OpenAL uninitialized in headless tests while still
  // returning non-null ILoadedSound handles so callers like ModSystemRifts do
  // not throw NullReferenceException. Setting Loaded = 2 (Vintage Story's
  // AudioMetaData loaded state) makes Load() and Load_Async() return
  // immediately without queueing background .ogg decoding on TyronThreadPool.
  public override AudioData CreateAudioData(IAsset asset) =>
      new AudioMetaData(asset) { Loaded = 2 };

  public override ILoadedSound CreateAudio(SoundParams sound, AudioData data) =>
      new NoopLoadedSound(sound);

  public override ILoadedSound CreateAudio(SoundParams sound, AudioData data,
                                           ClientMain game) =>
      new NoopLoadedSound(sound);

  public override void UpdateAudioListener(float posX, float posY, float posZ,
                                           float orientX, float orientY,
                                           float orientZ) {}

  public override void AddAudioSettingsWatchers() {}

  private class NoopLoadedSound(SoundParams soundParams) : ILoadedSound {
    private bool _playing;
    private bool _paused;

    // Non-zero duration avoids divide-by-zero in callers that divide by length.
    public float SoundLengthSeconds => 1f;
    public float PlaybackPosition { get; set; }
    public bool IsDisposed { get; private set; }
    public bool IsPlaying => !IsDisposed && _playing;
    public bool IsPaused => !IsDisposed && _paused;
    public bool IsFadingIn => false;
    public bool IsFadingOut => false;
    public bool HasStopped => IsDisposed || (!_playing && !_paused);
    public bool IsReady => true;
    public int Channels => 1;
    public SoundParams Params => soundParams;

    public void Start() {
      _playing = true;
      _paused = false;
    }

    public void Stop() {
      _playing = false;
      _paused = false;
    }

    public void Pause() {
      _playing = false;
      _paused = true;
    }

    public void Toggle(bool on) {
      if (on) {
        Start();
      } else {
        Stop();
      }
    }

    public void SetPitch(float val) {}
    public void SetPitchOffset(float val) {}
    public void SetVolume(float val) {}
    public void SetVolume() {}
    public void SetPosition(Vec3f position) {}
    public void SetPosition(float x, float y, float z) {}
    public void SetLooping(bool on) {}

    // Invoke fade completion callbacks synchronously so callers do not stall.
    public void FadeTo(double newVolume, float duration,
                       Action<ILoadedSound> onFaded) {
      onFaded?.Invoke(this);
    }

    public void FadeOut(float seconds, Action<ILoadedSound> onFadedOut) {
      onFadedOut?.Invoke(this);
    }

    public void FadeIn(float seconds, Action<ILoadedSound> onFadedIn) {
      onFadedIn?.Invoke(this);
    }

    public void FadeOutAndStop(float seconds) { Stop(); }
    public void SetLowPassfiltering(float value) {}
    public void SetReverb(float reverbDecayTime) {}
    public bool HasReverbStopped(long elapsedMilliseconds) => true;

    public void Dispose() {
      IsDisposed = true;
      _playing = false;
      _paused = false;
    }
  }
}
