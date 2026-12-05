// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// Registers the Linux native owners: the X11 display, DENICE's own PulseAudio client and its browser-redirection side,
/// the ALSA playback PCM and its browser-redirection side, and libc's image family. The Linux platform services call it.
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
        r.Shared<IX11Display>(_ => new X11Display());
        r.Shared<IPulseAudio>(_ => new PulseAudio());
        r.Shared<IPulseRedirectionHost>(_ => new PulseAudio());
        r.Shared<IAlsaPcm>(_ => new AlsaPcm());
        r.Shared<IAlsaRedirectionHost>(_ => new AlsaPcm());
        r.Shared<IImagePatcher>(_ => new LinuxImagePatcher());
    }
}
