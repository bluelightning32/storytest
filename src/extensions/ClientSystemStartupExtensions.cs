using System;
using System.Reflection;
using System.Threading;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class ClientSystemStartupExtensions {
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

  private static void JoinThreadField(ClientSystemStartup startup,
                                      FieldInfo field, int timeoutMs) {
    if (field.GetValue(startup) is Thread thread && thread.IsAlive) {
      thread.Join(timeoutMs);
    }
  }
}
