using System;
using System.Reflection;

using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace Delightful.StoryTest.Extensions;

internal static class NativeWindowExtensions {
  private static readonly ConstructorInfo NativeWindowCtor =
      typeof(NativeWindow).GetConstructor([typeof(NativeWindowSettings)]) ??
      throw new MissingMethodException(typeof(NativeWindow).FullName, ".ctor");

  private static readonly FieldInfo IsFocusedField =
      GetNonPublicField("_isFocused");
  private static readonly FieldInfo WindowPtrField =
      GetNonPublicField("<WindowPtr>k__BackingField");
  private static readonly FieldInfo ContextField =
      GetNonPublicField("<Context>k__BackingField");
  private static readonly FieldInfo ExistsField =
      GetNonPublicField("<Exists>k__BackingField");
  private static readonly FieldInfo MouseStateField =
      GetNonPublicField("<MouseState>k__BackingField");

  private static FieldInfo GetNonPublicField(string fieldName) {
    return typeof(NativeWindow)
               .GetField(fieldName,
                         BindingFlags.Instance | BindingFlags.NonPublic) ??
           throw new MissingFieldException(typeof(NativeWindow).FullName,
                                           fieldName);
  }

  extension(NativeWindow window) {
    /// <summary>
    /// Invokes <see cref="NativeWindow"/>'s constructor directly on an
    /// uninitialized subclass instance (such as a <c>GameWindowNative</c>
    /// created via <see
    /// cref="System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject"/>).
    /// </summary>
    internal void InvokeBaseConstructor(NativeWindowSettings settings) {
      _ = NativeWindowCtor.Invoke(window, [settings]);
    }

    /// <summary>
    /// Sets <see cref="NativeWindow"/>'s private <c>_isFocused</c> field
    /// (named <c>MutableIsFocused</c> because
    /// <see cref="NativeWindow.IsFocused"/> is read-only).
    /// </summary>
    internal bool MutableIsFocused {
      // Use the already existing NativeWindow.IsFocused getter.
      set => IsFocusedField.SetValue(window, value);
    }

    /// <summary>
    /// Populates an uninitialized <see cref="NativeWindow"/> from an already
    /// created native GLFW window pointer and OpenGL context.
    /// </summary>
    internal unsafe void InitializeFromGlfwWindow(Window * windowPtr,
                                                  GLFWGraphicsContext context) {
      WindowPtrField.SetValue(window, Pointer.Box(windowPtr, typeof(Window *)));
      ContextField.SetValue(window, context);
      ExistsField.SetValue(window, true);
      IsFocusedField.SetValue(window, true);
      MouseStateField.SetValue(
          window,
          Activator.CreateInstance(typeof(MouseState), nonPublic: true));
    }
  }
}
