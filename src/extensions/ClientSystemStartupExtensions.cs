using System;
using System.Reflection;
using System.Threading;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class ClientSystemStartupExtensions {
  private static readonly FieldInfo ItemShapesPrerequisitesField =
      GetNonPublicField("itemShapesPrerequisites");
  private static readonly FieldInfo BlockShapesPrerequisitesField =
      GetNonPublicField("blockShapesPrerequisites");
  private static readonly FieldInfo CollectionThreadBlockAtlasField =
      GetNonPublicField("collectionThreadBlockAtlas");
  private static readonly FieldInfo CollectionThreadItemAtlasField =
      GetNonPublicField("collectionThreadItemAtlas");
  private static readonly FieldInfo CollectionThreadEntityAtlasField =
      GetNonPublicField("collectionThreadEntityAtlas");

  private static FieldInfo GetNonPublicField(string fieldName) {
    return typeof(ClientSystemStartup)
               .GetField(fieldName,
                         BindingFlags.Instance | BindingFlags.NonPublic) ??
           throw new MissingFieldException(typeof(ClientSystemStartup).FullName,
                                           fieldName);
  }

  extension(ClientSystemStartup startup) {
    /// <summary>
    /// Reads <c>ClientSystemStartup.itemShapesPrerequisites</c>.
    /// </summary>
    public int ItemShapesPrerequisites =>
        (int)ItemShapesPrerequisitesField.GetValue(startup);

    /// <summary>
    /// Reads <c>ClientSystemStartup.blockShapesPrerequisites</c>.
    /// </summary>
    public int BlockShapesPrerequisites =>
        (int)BlockShapesPrerequisitesField.GetValue(startup);

    /// <summary>
    /// Decrements <c>itemShapesPrerequisites</c> and
    /// <c>blockShapesPrerequisites</c> before
    /// <c>HandleServerAssets_Initial()</c> runs so
    /// <c>HandleServerAssets_Step1()</c> launches only the entity-atlas and
    /// colormap pipeline. Call
    /// <see cref="ClientSystemStartup.StartLoadingItemShapesWhenReady"/> and
    /// <see cref="ClientSystemStartup.StartLoadingBlockShapesWhenReady"/> once
    /// the preceding stage has finished to avoid Vintage Story's unlocked
    /// <c>BlockAtlasManager.textureNamesDict</c> and <c>GameLaunchTasks</c>
    /// startup races.
    /// </summary>
    public void DeferItemAndBlockAtlasLoading() {
      ItemShapesPrerequisitesField.SetValue(
          startup, (int)ItemShapesPrerequisitesField.GetValue(startup) - 1);
      BlockShapesPrerequisitesField.SetValue(
          startup, (int)BlockShapesPrerequisitesField.GetValue(startup) - 1);
    }

    /// <summary>
    /// Joins <c>collectionThreadEntityAtlas</c> if it has started, returning
    /// <c>true</c> once the thread has exited.
    /// </summary>
    public bool TryJoinEntityCollectionThread(int timeoutMs = 10) =>
        TryJoinThreadField(startup, CollectionThreadEntityAtlasField,
                           timeoutMs);

    /// <summary>
    /// Joins <c>collectionThreadItemAtlas</c> if it has started, returning
    /// <c>true</c> once the thread has exited.
    /// </summary>
    public bool TryJoinItemCollectionThread(int timeoutMs = 10) =>
        TryJoinThreadField(startup, CollectionThreadItemAtlasField, timeoutMs);

    /// <summary>
    /// Joins <c>collectionThreadBlockAtlas</c> if it has started, returning
    /// <c>true</c> once the thread has exited.
    /// </summary>
    public bool TryJoinBlockCollectionThread(int timeoutMs = 10) =>
        TryJoinThreadField(startup, CollectionThreadBlockAtlasField, timeoutMs);

    /// <summary>
    /// Joins <see cref="ClientSystemStartup"/>'s three background
    /// atlas-collection threads (<c>collectionThreadBlockAtlas</c>,
    /// <c>collectionThreadItemAtlas</c>, <c>collectionThreadEntityAtlas</c>) if
    /// still unwinding after asset loading completes or fails.
    /// </summary>
    /// <param name="timeoutMs">Maximum wait per thread in milliseconds.</param>
    public void JoinCollectionThreads(int timeoutMs = 1000) {
      JoinThreadField(startup, CollectionThreadBlockAtlasField, timeoutMs);
      JoinThreadField(startup, CollectionThreadItemAtlasField, timeoutMs);
      JoinThreadField(startup, CollectionThreadEntityAtlasField, timeoutMs);
    }
  }

  private static bool TryJoinThreadField(ClientSystemStartup startup,
                                         FieldInfo field, int timeoutMs) {
    if (field.GetValue(startup) is not Thread thread ||
        (thread.ThreadState & ThreadState.Unstarted) != 0) {
      return false;
    }
    if (thread.IsAlive) {
      _ = thread.Join(timeoutMs);
    }
    return !thread.IsAlive;
  }

  private static void JoinThreadField(ClientSystemStartup startup,
                                      FieldInfo field, int timeoutMs) {
    if (field.GetValue(startup) is Thread thread && thread.IsAlive) {
      thread.Join(timeoutMs);
    }
  }
}
