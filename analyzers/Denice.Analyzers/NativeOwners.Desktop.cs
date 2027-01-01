// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>The shared desktop core's row of the native owner table.</summary>
internal static partial class NativeOwners
{
    /// <summary>The CEF library, as the CEF binding imports it and the loader's import resolver names it.</summary>
    internal const string LibCef = "libcef";

    /// <summary>The namespace of the CEF binding (CefGlue), the managed surface of <see cref="LibCef"/>.</summary>
    internal const string CefGlueNamespace = "Xilium.CefGlue";

    /// <summary>The shared desktop core's browser namespace, where the OS owners' shared interfaces are declared.</summary>
    internal const string DesktopBrowserNamespace = CrossPlatformBoundary.DesktopName + ".Browser";

    /// <summary>
    /// The OS's exit signal for a process Denice watches (Chromium's graphics process), declared in the shared desktop core
    /// and owned in each OS's <c>*.Native</c> assembly: kqueue on macOS, pidfd on Linux, the process handle on Windows.
    /// </summary>
    internal const string ProcessExitsName = "IProcessExits";

    // The one CEF browser lives in Denice.Desktop, and its native half in Denice.Desktop.Native (no native code outside a
    // *.Native assembly): ICefRuntimeLoader loads the CEF library each OS deploys by the path CefRuntimeLocator finds and
    // binds the binding's imports to it, so its row loads a packaged library; it also reads the memory CEF lends its render
    // and audio handlers. The rows are built inside the method (see MacOsEntries).
    private static ImmutableArray<NativeOwnerEntry> DesktopEntries()
    {
        Func<Compilation, bool> inDesktopNative = OwnerClass.InAssembly(CrossPlatformBoundary.DesktopNativeName);
        OwnerRow cefRuntimeLoader = OwnerRow.LoadingPackagedLibrary(CrossPlatformBoundary.DesktopNativeName, "ICefRuntimeLoader", inDesktopNative);

        return ImmutableArray.Create(NativeOwnerEntry.WholeLibrary(LibCef, cefRuntimeLoader));
    }
}
