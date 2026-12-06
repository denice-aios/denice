// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Proof;

/// <summary>
/// Registers the Linux redirection proof's page speech capture. The proof's own run calls it, beside the Linux platform
/// services and its <see cref="ISpeechCaptureObserver"/>; the Linux platform services cannot, as this assembly is built on
/// theirs.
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
        r.Shared<PulseSpeechCapture>(_ => new PulseSpeechCapture());
    }
}
