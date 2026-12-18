// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>The shared desktop core's row of the native owner table.</summary>
internal static partial class NativeOwners
{
    /// <summary>The CEF library, as the CEF binding imports it and the loader's import resolver names it.</summary>
    internal const string LibCef = "libcef";

    /// <summary>The shared desktop core's browser namespace, where the OS owners' shared interfaces are declared.</summary>
    internal const string DesktopBrowserNamespace = CrossPlatformBoundary.DesktopName + ".Browser";

    /// <summary>The shared desktop core's frames namespace, where the frames thread's per-OS priority is declared.</summary>
    internal const string DesktopFramesNamespace = CrossPlatformBoundary.DesktopName + ".Frames";

    /// <summary>
    /// The OS's exit signal for a process Denice watches (Chromium's graphics process), declared in the shared desktop core
    /// and owned in each OS's implementation library: kqueue on macOS, pidfd on Linux, the process handle on Windows.
    /// </summary>
    internal const string ProcessExitsName = "IProcessExits";

    // The one CEF browser lives in Denice.Desktop, so the one load of the CEF library each OS deploys does too: ICefRuntimeLoader
    // loads it by the path CefRuntimeLocator finds and binds the binding's imports to it, so its row loads a packaged
    // library. The rows are built inside the method (see MacOsEntries).
    private static ImmutableArray<NativeOwnerEntry> DesktopEntries()
    {
        Func<Compilation, bool> inDesktop = OwnerClass.InAssembly(CrossPlatformBoundary.DesktopName);
        OwnerRow cefRuntimeLoader = OwnerRow.LoadingPackagedLibrary(DesktopBrowserNamespace, "ICefRuntimeLoader", inDesktop);

        return ImmutableArray.Create(NativeOwnerEntry.WholeLibrary(LibCef, cefRuntimeLoader));
    }
}
