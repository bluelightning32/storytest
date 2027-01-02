using System;
using System.Collections.Generic;
using System.Reflection;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class ShaderRegistryExtensions {
  private static readonly FieldInfo ShaderProgramsField =
      GetNonPublicStaticField("shaderPrograms");
  private static readonly FieldInfo ShaderNamesField =
      GetNonPublicStaticField("shaderNames");
  private static readonly FieldInfo ShaderIdsByNameField =
      GetNonPublicStaticField("shaderIdsByName");
  private static readonly FieldInfo IncludesField =
      GetNonPublicStaticField("includes");
  private static readonly FieldInfo NextPassIdField =
      GetNonPublicStaticField("nextPassId");

  private static FieldInfo GetNonPublicStaticField(string fieldName) {
    return typeof(ShaderRegistry)
               .GetField(fieldName,
                         BindingFlags.Static | BindingFlags.NonPublic) ??
           throw new MissingFieldException(typeof(ShaderRegistry).FullName,
                                           fieldName);
  }

  /// <summary>
  /// Disposes all non-null shader programs registered in
  /// <see cref="ShaderRegistry"/> and resets its registration tables so OpenGL
  /// handles do not leak and repeated <see cref="ShaderRegistry.Load"/>,
  /// <see cref="ShaderRegistry.ReloadShaders"/>, or mod
  /// <see cref="ShaderRegistry.RegisterShaderProgram(string, ShaderProgram)"/>
  /// calls do not exhaust the fixed-size <c>shaderPrograms</c> array across
  /// <see cref="TestClient"/> instances.
  /// </summary>
  internal static void DisposeAllShaderPrograms() {
    if (ShaderProgramsField.GetValue(null) is ShaderProgram[] programs) {
      for (int i = 0; i < programs.Length; i++) {
        programs[i]?.Dispose();
        programs[i] = null;
      }
    }
    if (ShaderNamesField.GetValue(null) is string[] names) {
      Array.Clear(names);
    }
    if (ShaderIdsByNameField.GetValue(null)
            is Dictionary<string, int> idsByName) {
      idsByName.Clear();
    }
    if (IncludesField.GetValue(null) is Dictionary<string, string> includes) {
      includes.Clear();
    }
    NextPassIdField.SetValue(null, 0);
  }
}
