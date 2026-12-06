// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// Registers the Windows redirection proof: its redirection probe in place of production's, and its activation
/// diagnostics. A proof test registers it on its own layer, on top of the Windows platform services; the Windows platform
/// services cannot, as this assembly is built on theirs.
/// </summary>
internal static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IWindowsRedirectionProbe>(_ => new WindowsRedirectionProof());
        r.Shared<IComActivationProbe>(_ => new ActivationDiagnostics());
    }
}
