// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>
/// Loads the native CEF library at the path <see cref="CefRuntimeLocator"/> finds in the deployed payload (the framework on
/// macOS, libcef.dll on Windows, libcef.so on Linux) and resolves the CEF binding's <c>libcef</c> imports to it.
/// </summary>
internal sealed class CefRuntimeLoader : ICefRuntimeLoader
{
    private CefRuntimeLoader()
    {
    }

    /// <summary>Gets the loader.</summary>
    internal static ICefRuntimeLoader Instance { get; } = new CefRuntimeLoader();

    /// <inheritdoc />
    public void Load()
    {
        string nativeLibrary = CefRuntimeLocator.FindLibrary() ?? throw new InvalidOperationException("The CEF native library was not deployed.");
        nint nativeHandle = NativeLibrary.Load(nativeLibrary);
        NativeLibrary.SetDllImportResolver(typeof(CefRuntime).Assembly, (name, assembly, path) => string.Equals(name, "libcef", StringComparison.Ordinal) ? nativeHandle : nint.Zero);
        CefRuntime.Load();
    }
}
