using System.Reflection;

using Vintagestory.Common;
using Vintagestory.Common.Database;

namespace Delightful.StoryTest.Extensions;

public static class GameDatabaseExtensions {
  extension(GameDatabase db) {
    public IGameDbConnection Conn {
      get {
        FieldInfo fieldInfo = typeof(GameDatabase)
                                  .GetField("conn", BindingFlags.Instance |
                                                        BindingFlags.NonPublic);
        return (IGameDbConnection)fieldInfo.GetValue(db);
      }
      set {
        FieldInfo fieldInfo = typeof(GameDatabase)
                                  .GetField("conn", BindingFlags.Instance |
                                                        BindingFlags.NonPublic);
        fieldInfo.SetValue(db, value);
      }
    }
    public string MutableDatabaseFilename {
      // use the already existing getter
      set {
        FieldInfo fieldInfo =
            typeof(GameDatabase)
                .GetField("databaseFilename",
                          BindingFlags.Instance | BindingFlags.NonPublic);
        fieldInfo.SetValue(db, value);
      }
    }
  }
}