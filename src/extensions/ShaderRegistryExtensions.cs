using System;
using System.Reflection;

using Vintagestory.Client.NoObf;

namespace Delightful.StoryTest.Extensions;

internal static class ShaderRegistryExtensions {
  private static readonly FieldInfo ShaderProgramsField =
      typeof(ShaderRegistry)
          .GetField("shaderPrograms",
                    BindingFlags.Static | BindingFlags.NonPublic) ??
      throw new MissingFieldException(typeof(ShaderRegistry).FullName,
                                      "shaderPrograms");

  /// <summary>
  /// Disposes all non-null shader programs registered in
  /// <see cref="ShaderRegistry"/> and clears their slots so OpenGL handles do
  /// not leak across <see cref="TestClient"/> instances.
  /// </summary>
  internal static void DisposeAllShaderPrograms() {
    if (ShaderProgramsField.GetValue(null) is not ShaderProgram[] programs) {
      return;
    }
    for (int i = 0; i < programs.Length; i++) {
      programs[i]?.Dispose();
      programs[i] = null;
    }
  }
}
