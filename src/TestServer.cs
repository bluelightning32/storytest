using System;
using System.Reflection;

using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Server;

namespace Delightful.StoryTest;

public class TestServer(ServerMain server) : IDisposable {
  public ServerMain Server = server;
  public IWorldAccessor World => Server.World;

  public ICoreServerAPI Api => (ICoreServerAPI)Server.Api;

  public void Dispose() {
    Server.Dispose();
    GC.SuppressFinalize(this);
  }

  public ServerPlayer GetOrAddPlayer(string name, string uid) {
    if (Server.PlayersByUid.TryGetValue(uid, out ServerPlayer player)) {
      return player;
    }
    ServerWorldPlayerData fakeData = ServerWorldPlayerData.CreateNew(name, uid);
    player = new(Server, fakeData);
    ConnectedClient client =
        new(1) { Player = player, FallbackPlayerName = name };

    FieldInfo clientField = player.GetType().GetField(
        "client", BindingFlags.Instance | BindingFlags.NonPublic);
    clientField.SetValue(player, client);
    Server.PlayersByUid.Add(uid, player);
    return player;
  }
}
