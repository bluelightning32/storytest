using Delightful.StoryTest.Extensions;

using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;

namespace Delightful.StoryTest.Test;

[TestClass]
public class FakeClientPlatformTest {
  [TestMethod]
  public void StubsAudioAndGuardsNullCrashReporterAndXPlatInterface() {
    using HeadlessGlContext gl = new(64, 32);
    TestLogger logger = new();
    ClientPlatformWindows real = new(null);
    real.ConfigureForHeadless(logger, new Size2i(64, 32), gl.Window);
    FakeClientPlatform platform = new(real);

    // Inherited forwarding still delegates to Real.
    Assert.AreSame(logger, platform.Logger);
    gl.MakeCurrent();
    Assert.IsGreaterThan(0, platform.GlGetMaxTextureSize());

    // Null-guarded hooks succeed when XPlatInterface and crashreporter are
    // unset.
    Assert.IsEmpty(platform.GetAvailableCodecs());
    platform.AddOnCrash(new OnCrashHandler());
    platform.ClearOnCrash();

    // Audio overrides avoid initializing OpenAL.
    Assert.IsEmpty(platform.AvailableAudioDevices);
    Assert.IsNull(platform.CurrentAudioDevice);
    platform.MasterSoundLevel = 0.5f;
    Assert.AreEqual(0.5f, platform.MasterSoundLevel);
    platform.UpdateAudioListener(0f, 0f, 0f, 0f, 0f, -1f);
    platform.AddAudioSettingsWatchers();

    AudioData audioData = platform.CreateAudioData(
        new Asset(new AssetLocation("game:sounds/test.ogg")));
    Assert.AreEqual(2, audioData.Loaded);

    SoundParams soundParams = new(new AssetLocation("game:sounds/test.ogg"));
    using ILoadedSound sound = platform.CreateAudio(soundParams, audioData);
    Assert.AreSame(soundParams, sound.Params);
    Assert.IsTrue(sound.IsReady);
    Assert.IsTrue(sound.HasStopped);

    sound.Start();
    Assert.IsTrue(sound.IsPlaying);
    Assert.IsFalse(sound.IsPaused);

    sound.Pause();
    Assert.IsFalse(sound.IsPlaying);
    Assert.IsTrue(sound.IsPaused);

    sound.Stop();
    Assert.IsFalse(sound.IsPlaying);
    Assert.IsFalse(sound.IsPaused);
    Assert.IsTrue(sound.HasStopped);

    bool fadeOutCompleted = false;
    sound.FadeOut(0.1f,
                  _ => fadeOutCompleted = true);
    Assert.IsTrue(fadeOutCompleted);

    sound.Dispose();
    Assert.IsTrue(sound.IsDisposed);
    Assert.IsFalse(sound.IsPlaying);
    Assert.IsFalse(sound.IsPaused);
    Assert.IsTrue(sound.HasStopped);
  }
}
