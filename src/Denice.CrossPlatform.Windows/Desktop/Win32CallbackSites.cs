// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// The Windows desktop's native callback sites and the exception types each one documents (core-layering design §4, the
/// per-site table). Each reports to the graphics recorder.
/// </summary>
internal static class Win32CallbackSites
{
    /// <summary>The desktop window's procedure.</summary>
    internal static readonly CallbackSite WindowProcedure = CallbackSite.Create(nameof(WindowProcedure), typeof(ObjectDisposedException));
}
