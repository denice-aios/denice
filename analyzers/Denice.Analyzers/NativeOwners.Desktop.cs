// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>The shared desktop core's row of the native owner table.</summary>
internal static partial class NativeOwners
{
    /// <summary>The CEF library, as the CEF binding imports it and the loader's import resolver names it.</summary>
    internal const string LibCef = "libcef";

    private const string DesktopBrowserNamespace = CrossPlatformBoundary.DesktopName + ".Browser";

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
