// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The one owner of the CEF library load (native owner table row <c>libcef</c>): it loads the native CEF runtime each OS
/// deploys and binds the CEF binding to it, the same way on every OS.
/// </summary>
internal interface ICefRuntimeLoader
{
    /// <summary>Loads the deployed native CEF library, binds the CEF binding's imports to it and loads the CEF runtime; once per process.</summary>
    void Load();
}
