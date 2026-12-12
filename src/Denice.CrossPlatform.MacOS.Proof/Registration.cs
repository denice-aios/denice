// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Proof;

/// <summary>
/// Registers the macOS browser-audio redirection proof's probe (<see cref="MacRedirectionProof"/>) as the browser audio's
/// <see cref="ICoreAudioProbe"/> and as the redirection's trace probe (<see cref="IRedirectionProbe"/>). This assembly
/// references the macOS platform, so the platform's own Register cannot call it: a proof test
/// registers it in a layer above the platform's, replacing the normal run's probes.
/// </summary>
internal static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<ICoreAudioProbe>(_ => new MacRedirectionProof());
        r.Shared<IRedirectionProbe>(l => l.Get<ICoreAudioProbe>());
    }
}
