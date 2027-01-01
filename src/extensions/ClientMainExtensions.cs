using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class ClientMainExtensions {
  private static readonly FieldInfo CsStartupField =
      GetNonPublicField("csStartup");
  private static readonly FieldInfo ClientThreadsCtsField =
      GetNonPublicField("_clientThreadsCts");
  private static readonly FieldInfo ClientThreadsField =
      GetNonPublicField("clientThreads");
  private static readonly FieldInfo AssetLoadingOffThreadField =
      GetNonPublicField("AssetLoadingOffThread");

  private static FieldInfo GetNonPublicField(string fieldName) {
    return typeof(ClientMain)
               .GetField(fieldName,
                         BindingFlags.Instance | BindingFlags.NonPublic) ??
           throw new MissingFieldException(typeof(ClientMain).FullName,
                                           fieldName);
  }

  extension(ClientMain client) {
    /// <summary>
    /// Gets <see cref="ClientMain"/>'s private <c>csStartup</c> system so
    /// <see cref="TestClient"/> can join atlas-collection threads after asset
    /// loading completes or fails.
    /// </summary>
    public ClientSystemStartup CsStartup =>
        (ClientSystemStartup)CsStartupField.GetValue(client);

    /// <summary>
    /// Gets or sets <see cref="ClientMain"/>'s private
    /// <c>_clientThreadsCts</c> cancellation token source used to stop
    /// background <c>ClientThread</c> workers.
    /// </summary>
    public CancellationTokenSource ClientThreadsCts {
      get => (CancellationTokenSource)ClientThreadsCtsField.GetValue(client);
      set => ClientThreadsCtsField.SetValue(client, value);
    }

    /// <summary>
    /// Gets <see cref="ClientMain"/>'s private mutable <c>clientThreads</c>
    /// list.
    /// </summary>
    public List<Thread> ClientThreads =>
        (List<Thread>)ClientThreadsField.GetValue(client);

    /// <summary>
    /// Reads <see cref="ClientMain"/>'s internal <c>AssetLoadingOffThread</c>
    /// flag (cleared when <c>HandleServerAssets_Step9</c> begins async block
    /// tessellation).
    /// </summary>
    public bool AssetLoadingOffThread =>
        (bool)AssetLoadingOffThreadField.GetValue(client);
  }
}
