// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The Linux desktop's native callback sites and the exception types each one documents (core-layering design §4, the
/// per-site table). Each reports to the graphics recorder.
/// </summary>
internal static class X11CallbackSites
{
    /// <summary>The X error handler installed during desktop startup; its error is data, so no type is documented.</summary>
    internal static readonly CallbackSite X11Error = CallbackSite.Create(nameof(X11Error));
}
