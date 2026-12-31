using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Delightful.StoryTest;

/// <summary>
/// Soft-dependency helper that dynamically skips the current unit test (so it
/// is reported as Skipped rather than Failed or omitted) without taking a hard
/// package reference on MSTest, NUnit, xUnit, or TUnit.
/// </summary>
internal static class TestSkipper {
  private const string XunitV3DynamicSkipPrefix = "$XunitDynamicSkip$";

  /// <summary>
  /// Default <see cref="ServerOptions.SkipHandler"/> implementation. Marks the
  /// currently running test as skipped with <paramref name="reason"/> by
  /// detecting the active test framework at runtime.
  /// </summary>
  internal static void Skip(string reason) {
    Action<string> frameworkSkipper =
        TryResolveFrameworkSkipper(AppDomain.CurrentDomain.GetAssemblies()) ??
        throw new InvalidOperationException(
            $"Cannot skip test ({reason}): no supported test framework " +
            "(MSTest, NUnit, TUnit, or xUnit v3) was detected at runtime. " +
            "Set SkipHandler on your ServerOptions instance to throw your " +
            "framework's skip exception.");

    frameworkSkipper(reason);
    throw new InvalidOperationException(
        $"Test framework skip helper returned without throwing ({reason}).");
  }

  /// <summary>
  /// Searches <paramref name="assemblies"/> for a supported test framework's
  /// dynamic-skip API and returns a delegate that throws its skip exception
  /// (or <c>null</c> if none is loaded).
  /// </summary>
  internal static Action<string>
  TryResolveFrameworkSkipper(IEnumerable<Assembly> assemblies) {
    ArgumentNullException.ThrowIfNull(assemblies);
    Assembly[] loaded = [..assemblies];
    return TryResolveFrameworkSkipper(fullTypeName =>
                                          FindLoadedType(loaded, fullTypeName),
                                      loaded.Select(a => a.GetName().Name));
  }

  /// <summary>
  /// Resolves a dynamic-skip delegate using injectable type and assembly-name
  /// lookups so unit tests can verify every framework branch with fake types
  /// and zero reflection in <c>test/</c>.
  /// </summary>
  internal static Action<string>
  TryResolveFrameworkSkipper(Func<string, Type> findType,
                             IEnumerable<string> loadedAssemblyNames) {
    ArgumentNullException.ThrowIfNull(findType);
    ArgumentNullException.ThrowIfNull(loadedAssemblyNames);
    string[] assemblyNames = [..loadedAssemblyNames];

    // Equivalent to:
    //   Microsoft.VisualStudio.TestTools.UnitTesting.Assert.Inconclusive(reason);
    if (TryCreateStaticMethodSkipper(
            findType, "Microsoft.VisualStudio.TestTools.UnitTesting.Assert",
            "Inconclusive") is Action<string> mstestSkipper) {
      return mstestSkipper;
    }

    // Equivalent to:
    //   NUnit.Framework.Assert.Ignore(reason);
    if (TryCreateStaticMethodSkipper(findType, "NUnit.Framework.Assert",
                                     "Ignore") is Action<string> nunitSkipper) {
      return nunitSkipper;
    }

    // Equivalent to:
    //   TUnit.Core.Skip.Test(reason);
    if (TryCreateStaticMethodSkipper(findType, "TUnit.Core.Skip", "Test")
            is Action<string> tunitSkipper) {
      return tunitSkipper;
    }

    // xUnit v3 recognizes any exception whose message starts with
    // "$XunitDynamicSkip$" as a dynamic test skip with no reflection needed.
    if (assemblyNames.Any(name => name?.StartsWith(
                              "xunit.v3.", StringComparison.OrdinalIgnoreCase)
                                      is true)) {
      return reason => throw new Exception(XunitV3DynamicSkipPrefix + reason);
    }

    // xUnit v2 has no built-in dynamic skip exception type. Surface an
    // actionable error pointing to ServerOptions.SkipHandler.
    if (assemblyNames.Any(
            name => string.Equals(name, "xunit.core",
                                  StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "xunit.assert",
                                  StringComparison.OrdinalIgnoreCase))) {
      return reason => throw new InvalidOperationException(
                 $"Cannot skip test ({reason}): xUnit v2 does not provide a " +
                 "built-in dynamic skip exception. Set SkipHandler on your " +
                 "ServerOptions instance (for example, to call " +
                 "Xunit.SkippableFact's Skip.If(true, reason)) or upgrade to " +
                 "xUnit v3.");
    }

    return null;
  }

  private static Type FindLoadedType(Assembly[] assemblies,
                                     string fullTypeName) {
    foreach (Assembly assembly in assemblies) {
      try {
        Type type = assembly.GetType(fullTypeName, throwOnError: false);
        if (type != null) {
          return type;
        }
      } catch (Exception) {
        continue;
      }
    }
    return null;
  }

  private static Action<string>
  TryCreateStaticMethodSkipper(Func<string, Type> findType, string fullTypeName,
                               string methodName) {
    Type type = findType(fullTypeName);
    MethodInfo method =
        type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static,
                        binder: null, types: [typeof(string)], modifiers: null);
    // Bind directly via CreateDelegate so the framework's skip exception
    // propagates unwrapped (no TargetInvocationException or reflection frames).
    return method?.CreateDelegate<Action<string>>();
  }
}
