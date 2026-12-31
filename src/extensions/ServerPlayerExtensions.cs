using System.Reflection;

using Vintagestory.Server;

namespace Delightful.StoryTest.Extensions;

public static class ServerPlayerExtensions {
  extension(ServerPlayer player) {
    /// <summary>
    /// Gets or sets the internal <c>ServerPlayer.client</c> field linking a
    /// player to its active <see cref="ConnectedClient"/> (or <c>null</c> while
    /// offline).
    /// </summary>
    public ConnectedClient Client {
      get {
        FieldInfo fieldInfo =
            typeof(ServerPlayer)
                .GetField("client",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        return (ConnectedClient)fieldInfo.GetValue(player);
      }
      set {
        FieldInfo fieldInfo =
            typeof(ServerPlayer)
                .GetField("client",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        fieldInfo.SetValue(player, value);
      }
    }
  }
}
