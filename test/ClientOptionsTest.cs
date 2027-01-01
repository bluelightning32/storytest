using Vintagestory.API.Common;
using Vintagestory.Client.NoObf;
using Vintagestory.Common;
using Vintagestory.ServerMods;

namespace Delightful.StoryTest.Test;

[TestClass]
public class ClientOptionsTest {
  [TestMethod]
  public void ResolveAllowListsAppliesClientOverridesAndMusicRule() {
    ServerOptions serverOptions = ServerOptions.EmptyWorld();
    serverOptions.AllowedBlockFiles = ["rock.json"];

    ClientOptions options = new();
    Assert.ThrowsExactly<ArgumentNullException>(
        () => options.ResolveAllowLists(null));

    Dictionary<AssetCategory, HashSet<string>> defaultLists =
        options.ResolveAllowLists(serverOptions);
    Assert.HasCount(1, defaultLists[AssetCategory.blocktypes]);
    Assert.Contains("rock.json", defaultLists[AssetCategory.blocktypes]);
    Assert.IsFalse(defaultLists.ContainsKey(AssetCategory.textures));
    Assert.IsFalse(defaultLists.ContainsKey(AssetCategory.shapes));
    Assert.IsFalse(defaultLists.ContainsKey(AssetCategory.shaders));
    Assert.IsFalse(defaultLists.ContainsKey(AssetCategory.shaderincludes));
    Assert.IsFalse(defaultLists.ContainsKey(AssetCategory.sounds));
    Assert.IsEmpty(defaultLists[AssetCategory.music]);

    options.AllowedTextureFiles = ["granite.png"];
    options.AllowedShapeFiles = ["cube.json"];
    Dictionary<AssetCategory, HashSet<string>> explicitLists =
        options.ResolveAllowLists(serverOptions);
    Assert.HasCount(1, explicitLists[AssetCategory.textures]);
    Assert.Contains("granite.png", explicitLists[AssetCategory.textures]);
    Assert.HasCount(1, explicitLists[AssetCategory.shapes]);
    Assert.Contains("cube.json", explicitLists[AssetCategory.shapes]);

    ServerOptions unfilteredServer = new() { DisallowByDefault = false };
    Dictionary<AssetCategory, HashSet<string>> musicDeniedLists =
        options.ResolveAllowLists(unfilteredServer);
    Assert.IsEmpty(musicDeniedLists[AssetCategory.music]);

    options.AllowSystems.Add(typeof(SystemMusicEngine));
    Dictionary<AssetCategory, HashSet<string>> musicAllowedLists =
        options.ResolveAllowLists(unfilteredServer);
    Assert.IsFalse(musicAllowedLists.ContainsKey(AssetCategory.music));
  }

  [TestMethod]
  public void SystemAndModAllowListsOverrideDenyLists() {
    ClientOptions options = new();
    Assert.ThrowsExactly<ArgumentNullException>(
        () => options.IsClientSystemAllowed(null));
    Assert.IsFalse(options.IsClientSystemAllowed(typeof(SystemMusicEngine)));
    Assert.IsFalse(options.IsClientSystemAllowed(typeof(SystemRenderTerrain)));
    Assert.IsTrue(options.IsClientSystemAllowed(typeof(SystemNetworkProcess)));

    options.AllowSystems.Add(typeof(SystemMusicEngine));
    Assert.IsTrue(options.IsClientSystemAllowed(typeof(SystemMusicEngine)));

    options.DenySystems = [typeof(ClientSystem)];
    Assert.IsFalse(options.IsClientSystemAllowed(typeof(SystemNetworkProcess)));
    options.AllowSystems.Add(typeof(SystemNetworkProcess));
    Assert.IsTrue(options.IsClientSystemAllowed(typeof(SystemNetworkProcess)));

    ServerOptions serverOptions = ServerOptions.EmptyWorld();
    Assert.ThrowsExactly<ArgumentNullException>(
        () => options.IsModSystemAllowed(null, serverOptions));
    Assert.ThrowsExactly<ArgumentNullException>(
        () => options.IsModSystemAllowed(typeof(ModStdWorldGen), null));

    // DenyModSystems == null inherits serverOptions.DenyModSystems.
    Assert.IsFalse(
        options.IsModSystemAllowed(typeof(ModStdWorldGen), serverOptions));

    options.DenyModSystems = [];
    Assert.IsTrue(
        options.IsModSystemAllowed(typeof(ModStdWorldGen), serverOptions));

    options.DenyModSystems = [typeof(ModStdWorldGen)];
    Assert.IsFalse(
        options.IsModSystemAllowed(typeof(ModStdWorldGen), serverOptions));

    options.AllowModSystems.Add(typeof(ModStdWorldGen));
    Assert.IsTrue(
        options.IsModSystemAllowed(typeof(ModStdWorldGen), serverOptions));
  }

  [TestMethod]
  public void LogToAndLogToTestContextConfigureTestLogger() {
    List<string> emitted = [];
    ClientOptions options = new();
    Assert.IsInstanceOfType<TestLogger>(options.Logger);
    Assert.IsFalse(((TestLogger)options.Logger).IsOutputEnabled);
    Assert.ThrowsExactly<ArgumentNullException>(() => options.LogTo(null));

    options.LogTo(emitted.Add);
    Assert.IsTrue(((TestLogger)options.Logger).IsOutputEnabled);
    options.Logger.Notification("client log line");
    Assert.HasCount(1, emitted);
    Assert.Contains("client log line", emitted[0]);

    options.Logger = new NullLogger();
    options.LogTo(emitted.Add);
    Assert.IsInstanceOfType<TestLogger>(options.Logger);
    Assert.IsTrue(((TestLogger)options.Logger).IsOutputEnabled);

    options.Logger = null;
    options.LogTo(emitted.Add);
    Assert.IsInstanceOfType<TestLogger>(options.Logger);
    Assert.IsTrue(((TestLogger)options.Logger).IsOutputEnabled);

    options.Logger = null;
    options.LogToTestContext();
    Assert.IsInstanceOfType<TestLogger>(options.Logger);
    Assert.IsTrue(((TestLogger)options.Logger).IsOutputEnabled);
  }
}
