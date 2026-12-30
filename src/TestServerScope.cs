using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

using Vintagestory.API.Config;
using Vintagestory.Server;

namespace Delightful.StoryTest;

/// <summary>
/// Process-wide singleton coordinating Vintage Story's static
/// <see cref="GamePaths.DataPath"/> and <c>ServerMain.Logger</c> across live
/// <see cref="TestServer"/> instances. Tracking active servers lets overlapping
/// instances (such as <c>LoadAssets.VSItemsFiltered</c>) share one isolated
/// data directory, keep <c>ServerMain.Logger</c> non-null while any server
/// remains alive, and dispose in any order without deleting a folder still in
/// use.
/// </summary>
// Sealed to satisfy RCS1225 (private constructor).
internal sealed class TestServerScope {
  public static TestServerScope Instance { get; } = new();

  private readonly Lock _lock = new();
  private readonly List<TestServer> _activeServers = [];
  private string _originalDataPath;
  private string _isolatedDataPath;

  private TestServerScope() {}

  /// <summary>
  /// Registers <paramref name="server"/>. When it is the first live server,
  /// mirrors <c>ServerProgram..ctor</c> setting <c>GamePaths.DataPath</c> (from
  /// <c>--dataPath</c>), redirecting <c>GamePaths.DataPath</c> into a
  /// gitignored subdirectory under <c>AppDomain.CurrentDomain.BaseDirectory</c>
  /// instead of <c>/tmp</c> or the user's real <c>VintagestoryData</c> folder.
  /// Keeps <c>MagicNum</c> (<c>servermagicnumbers.json</c>),
  /// <c>PlayerDataManager</c> (<c>Playerdata/*.json</c>),
  /// <c>ServerSystemMacros</c> (<c>servermacros.json</c>),
  /// <c>ModLoader.UnpackPath</c> (<c>Cache/unpack</c>), <c>ModConfig/</c>, and
  /// <c>Logs/</c> out of the developer's game data and <c>/tmp</c>.
  /// </summary>
  public void Acquire(TestServer server) {
    lock (_lock) {
      if (_activeServers.Count == 0) {
        // Save the pre-test global GamePaths.DataPath so Release can restore it
        // once the last TestServer is disposed (preventing later non-TestServer
        // code from seeing a deleted folder).
        _originalDataPath = GamePaths.DataPath;
        string dataRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                                       "storytest-data");
        _isolatedDataPath =
            Path.Combine(dataRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_isolatedDataPath);
        GamePaths.DataPath = _isolatedDataPath;
      }
      _activeServers.Add(server);
    }
  }

  /// <summary>
  /// Unregisters <paramref name="server"/>. If another overlapping
  /// <see cref="TestServer"/> is still alive, restores static
  /// <c>ServerMain.Logger</c> to that server's logger (because
  /// <see cref="ServerMain.Dispose"/> nulls it). Once no
  /// <see cref="TestServer"/> remains alive, restores <c>GamePaths.DataPath</c>
  /// to its pre-test value and deletes the temporary directory under
  /// <c>AppDomain.CurrentDomain.BaseDirectory/storytest-data</c>.
  /// </summary>
  public void Release(TestServer server) {
    lock (_lock) {
      if (!_activeServers.Remove(server)) {
        return;
      }
      if (_activeServers.Count > 0) {
        ServerMain.Logger = _activeServers[^1].Options.Logger;
        return;
      }

      // Restore the static GamePaths.DataPath back to its pre-test location
      // (such as ~/.config/VintagestoryData or a caller-configured path) so
      // nothing outside TestServer points at the deleted test folder.
      GamePaths.DataPath = _originalDataPath;
      string dirToDelete = _isolatedDataPath;
      _isolatedDataPath = null;
      _originalDataPath = null;

      try {
        // Expected layout:
        // <AppDomain.CurrentDomain.BaseDirectory>/storytest-data/<32-char-guid>
        // Delete the per-scope <guid> directory recursively to remove any
        // temporary files written during the run.
        if (dirToDelete != null && Directory.Exists(dirToDelete)) {
          Directory.Delete(dirToDelete, true);
        }
        // Delete the parent storytest-data/ directory only when empty so the
        // test output folder is left clean without removing sibling <guid>
        // directories belonging to concurrent test processes.
        string parent =
            dirToDelete != null ? Path.GetDirectoryName(dirToDelete) : null;
        if (parent != null && Directory.Exists(parent) &&
            !Directory.EnumerateFileSystemEntries(parent).Any()) {
          Directory.Delete(parent, false);
        }
      } catch (IOException) {
      } catch (UnauthorizedAccessException) {
      }
    }
  }
}
