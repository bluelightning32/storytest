using System;
using System.Collections.Generic;

using Vintagestory;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest;

/// <summary>
/// Configuration options for a headless <see cref="TestClient"/> paired with a
/// <see cref="TestServer"/>.
/// </summary>
public class ClientOptions {
  /// <summary>
  /// Display name used when connecting this client's player to the server.
  /// </summary>
  public string PlayerName = "testplayer";

  /// <summary>
  /// Unique player identifier used when connecting this client's player to the
  /// server.
  /// </summary>
  public string PlayerUid = "testplayer-uid";

  /// <summary>
  /// Initial world position where the player entity is spawned on join.
  /// </summary>
  public Vec3d SpawnPosition = new(0.5, 2.0, 0.5);

  /// <summary>
  /// Virtual window width in pixels used for GUI layout and scissor clipping.
  /// </summary>
  public int WindowWidth = 1280;

  /// <summary>
  /// Virtual window height in pixels used for GUI layout and scissor clipping.
  /// </summary>
  public int WindowHeight = 720;

  /// <summary>
  /// GUI scale factor applied while composing and rendering dialogs.
  /// </summary>
  public float GuiScale = 1.0f;

  /// <summary>
  /// Maximum width and height (in pixels) of each texture atlas sheet, applied
  /// to both <c>ClientSettings.MaxTextureAtlasWidth</c> and
  /// <c>ClientSettings.MaxTextureAtlasHeight</c>. Defaults to <c>4096</c>.
  /// Vintage Story clamps this between <c>512</c> and the graphics driver's
  /// maximum texture size; textures that exceed one sheet allocate additional
  /// atlas pages automatically, while any single texture wider or taller than
  /// the configured limit throws <see cref="InvalidOperationException"/>.
  /// </summary>
  public int MaxTextureAtlasSize = 4096;

  /// <summary>
  /// Optional filename allowlist for vanilla <c>assets/survival/shapes/</c>
  /// files. When <c>null</c> (default), all vanilla shapes are lazily indexed
  /// by filename and decoded only when referenced by a loaded block, item, or
  /// test. Set to a non-null set (for example, <c>[]</c>) to restrict vanilla
  /// shapes explicitly.
  /// </summary>
  public HashSet<string> AllowedShapeFiles = null;

  /// <summary>
  /// Optional filename allowlist for vanilla <c>assets/survival/textures/</c>
  /// files. When <c>null</c> (default), all vanilla textures are lazily indexed
  /// by filename and decoded only when referenced by GUI backgrounds,
  /// colormaps, or loaded blocks/items. Set to a non-null set to restrict
  /// vanilla textures explicitly.
  /// </summary>
  public HashSet<string> AllowedTextureFiles = null;

  /// <summary>
  /// Controls whether <see cref="TestClient"/> connects a live loopback player
  /// to the paired <see cref="TestServer"/>.
  /// <para>Leave connected for gameplay tests involving synced chunks and block
  /// entities, inventories, <see cref="TestClient.RightClick"/>, dialogs
  /// or HUDs, <c>EntityPlayer</c>, and client-server packets. Disable for fast
  /// assets-only tests (~1 s) that only need client <c>ModSystem</c>s, shape
  /// tessellation, texture atlases, or runtime <c>CompositeTexture</c>
  /// baking.</para>
  /// <para>When connected, access the player server-side via
  /// <see cref="TestClient.ServerPlayer"/> (<c>null</c> in assets-only mode)
  /// and client-side via <c>TestClient.World.Player</c> or
  /// <c>TestClient.Client.EntityPlayer</c>.</para>
  /// <para>When <c>null</c> (default), connects automatically on Tiers 2–5 and
  /// runs assets-only on Tier 1 (<see cref="ServerOptions.AssetsOnly"/>).
  /// Setting <c>false</c> on Tiers 2–5 works and boots in assets-only mode.
  /// Setting <c>true</c> on Tier 1 throws
  /// <see cref="InvalidOperationException"/> because Tier 1 excludes the server
  /// chunk and entity-simulation systems (<c>ServerSystemSupplyChunks</c>,
  /// <c>ServerSystemEntitySimulation</c>) required for connected TestClient
  /// sessions.</para>
  /// </summary>
  public bool? ConnectPlayer = null;

  /// <summary>
  /// When <c>true</c> (default) and connecting a player whose
  /// <c>"createCharacter"</c> moddata is unset, marks character creation
  /// complete on the paired <see cref="TestServer"/> player before joining so
  /// <c>CharacterSystem</c> sends <c>DidSelect = true</c> instead of opening
  /// <c>GuiDialogCreateCharacter</c> and pausing the game. Set to <c>false</c>
  /// when testing the first-join character creation flow.
  /// </summary>
  public bool SkipCharacterCreation = true;

  /// <summary>
  /// Replacement logger used by <see cref="TestClient"/>. Defaults to an
  /// in-memory <see cref="TestLogger"/>.
  /// </summary>
  public Logger Logger = new TestLogger();

  /// <summary>
  /// Client systems allowed to stay active in <see cref="ClientMain"/>. Any
  /// system that inherits from a type in this list is kept. If a system
  /// matches both <see cref="AllowSystems"/> and <see cref="DenySystems"/>,
  /// <see cref="AllowSystems"/> wins.
  /// </summary>
  public List<Type> AllowSystems = [];

  /// <summary>
  /// Client systems to exclude from <see cref="ClientMain"/> after
  /// <c>ClientMain.Start()</c>. Any system that inherits from a type in this
  /// list is removed and disposed along with its tick listeners and renderers.
  /// If a system matches both <see cref="AllowSystems"/> and
  /// <see cref="DenySystems"/>, <see cref="AllowSystems"/> wins. By default,
  /// only client systems that spawn conflicting background tasks, overwrite
  /// programmatic player controls from keyboard state, depend on desktop
  /// <c>XPlatInterface</c>, or allocate terrain/decal GPU pools incompatible
  /// with filtered assets are denied, leaving all other safe client systems
  /// active.
  /// </summary>
  public List<Type> DenySystems = [..DefaultDeniedClientSystems];

  /// <summary>
  /// Client-side mod systems explicitly allowed to start. When non-empty,
  /// overrides <see cref="DenyModSystems"/> for matching types.
  /// </summary>
  public List<Type> AllowModSystems = [];

  /// <summary>
  /// Client-side mod systems excluded from starting. When <c>null</c>, inherits
  /// the connected <see cref="TestServer"/>'s
  /// <see cref="ServerOptions.DenyModSystems"/>.
  /// </summary>
  public List<Type> DenyModSystems = null;

  // ClientSystems that break headless deterministic tests:
  // - SystemMusicEngine: spawns background music loading/playback threads.
  // - SystemPlayerControl: overwrites EntityPlayer.Controls from KeyboardState
  //   every 20 ms, breaking programmatic player input and RightClick.
  // - SystemRenderNightSky: spawns a background TyronThreadPool task
  //   (NightSky.LoadBitMaps) reading star PNGs off-thread.
  // - SystemRenderTerrain: allocates ChunkRenderer GPU pools across all 7
  //   chunk render passes (unused in headless GUI/meshing tests).
  // - SystemRenderDecals: decodes textures/decal/ into a GPU atlas and fails
  //   with a 0x0 atlas when AllowedTextureFiles excludes decals.
  // - SystemVideoRecorder / SystemCinematicCamera: require XPlatInterface
  //   (null without X11/Wayland) and register EnumRenderStage.Done renderers.
  // - SystemCompressChunks: runs EnumRenderStage.Done chunk compaction on
  //   every StepTicks and calls GC.Collect on a 1000 ms tick listener.
  private static readonly Type[] DefaultDeniedClientSystems = [
    typeof(SystemMusicEngine),
    typeof(SystemPlayerControl),
    GetClientSystemType("Vintagestory.Client.NoObf.SystemRenderNightSky"),
    typeof(SystemRenderTerrain),
    typeof(SystemRenderDecals),
    typeof(SystemVideoRecorder),
    typeof(SystemCinematicCamera),
    GetClientSystemType("Vintagestory.Client.NoObf.SystemCompressChunks"),
  ];

  /// <summary>
  /// Enables forwarding client logs to <paramref name="writeLine"/>.
  /// </summary>
  /// <param name="writeLine">Callback invoked with each formatted log
  /// line.</param>
  public void LogTo(Action<string> writeLine) {
    ArgumentNullException.ThrowIfNull(writeLine);
    if (Logger is not TestLogger testLogger) {
      testLogger = new TestLogger();
      Logger = testLogger;
    }
    testLogger.EnableOutput(writeLine, true);
  }

  /// <summary>
  /// Enables forwarding client logs to the currently loaded test framework's
  /// output context (MSTest, NUnit, xUnit v3, or TUnit), detected at runtime
  /// with no hard package dependency.
  /// </summary>
  public void LogToTestContext() {
    if (Logger is not TestLogger testLogger) {
      testLogger = new TestLogger();
      Logger = testLogger;
    }
    testLogger.EnableTestContextLogging(true);
  }

  /// <summary>
  /// Resolves the per-category vanilla asset allowlists for <c>TestClient</c>
  /// starting from <paramref name="serverOptions"/>'s allowlists and applying
  /// client-side shape, texture, shader, sound, and music rules.
  /// </summary>
  /// <param name="serverOptions">Options from the paired
  /// <see cref="TestServer"/>.</param>
  /// <returns>Per-category filename allowlists (absent category means
  /// unfiltered).</returns>
  public Dictionary<AssetCategory, HashSet<string>>
  ResolveAllowLists(ServerOptions serverOptions) {
    ArgumentNullException.ThrowIfNull(serverOptions);
    Dictionary<AssetCategory, HashSet<string>> result =
        serverOptions.ResolveAllowLists();
    // Client startup requires base colormap textures and GUI backgrounds, and
    // mod or vanilla blocks often reference vanilla survival shapes/textures.
    // Lazily index all vanilla textures and shapes by default (decoding files
    // only on demand) unless ClientOptions specifies an explicit allowlist.
    if (AllowedTextureFiles != null) {
      result[AssetCategory.textures] = AllowedTextureFiles;
    } else {
      result.Remove(AssetCategory.textures);
    }
    if (AllowedShapeFiles != null) {
      result[AssetCategory.shapes] = AllowedShapeFiles;
    } else {
      result.Remove(AssetCategory.shapes);
    }
    // Client mod systems (for example, TemporalStabilityEffects and
    // ModSystemRifts) compile survival-mod GLSL shaders during StartClientSide
    // and gameplay packets, so shaders and includes must remain unfiltered.
    result.Remove(AssetCategory.shaders);
    result.Remove(AssetCategory.shaderincludes);
    // Client mod systems (for example, ModSystemRifts) expect sound asset
    // locations to exist; TestClient catalogs paths lazily with loadAsset:false
    // and routes CreateAudio to NoopLoadedSound so no .ogg files are decoded.
    result.Remove(AssetCategory.sounds);
    if (!IsClientSystemAllowed(typeof(SystemMusicEngine))) {
      // Keep survival/creative musicconfig.json out of SystemMusicEngine's
      // EarlyInitialise() when SystemMusicEngine is excluded.
      result[AssetCategory.music] = [];
    }
    return result;
  }

  /// <summary>
  /// Returns <c>true</c> if <paramref name="systemType"/> should remain active
  /// in <see cref="ClientMain"/> according to <see cref="AllowSystems"/> and
  /// <see cref="DenySystems"/>.
  /// </summary>
  /// <param name="systemType">The <see cref="ClientSystem"/> type to
  /// check.</param>
  public bool IsClientSystemAllowed(Type systemType) {
    ArgumentNullException.ThrowIfNull(systemType);
    return ServerOptions.IsTypeAllowed(systemType, AllowSystems, DenySystems);
  }

  /// <summary>
  /// Returns <c>true</c> if <paramref name="modSystemType"/> should start on
  /// the client according to <see cref="AllowModSystems"/> and
  /// <see cref="DenyModSystems"/> (falling back to
  /// <see cref="ServerOptions.DenyModSystems"/> on
  /// <paramref name="serverOptions"/> when <see cref="DenyModSystems"/> is
  /// <c>null</c>).
  /// </summary>
  /// <param name="modSystemType">The <see cref="ModSystem"/> type to
  /// check.</param>
  /// <param name="serverOptions">Options from the paired
  /// <see cref="TestServer"/>.</param>
  internal bool IsModSystemAllowed(Type modSystemType,
                                   ServerOptions serverOptions) {
    ArgumentNullException.ThrowIfNull(modSystemType);
    ArgumentNullException.ThrowIfNull(serverOptions);
    List<Type> denyList = DenyModSystems ?? serverOptions.DenyModSystems;
    return ServerOptions.IsTypeAllowed(modSystemType, AllowModSystems,
                                       denyList);
  }

  private static Type GetClientSystemType(string fullName) {
    return typeof(ClientMain).Assembly.GetType(fullName, throwOnError: true);
  }
}
