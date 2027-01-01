// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux browser-audio redirection, installed after CefRuntime.Load and before CefRuntime.Initialize through the
/// native library's PulseAudio owner (<see cref="IPulseRedirectionHost"/>): libcef.so's dlsym JUMP_SLOT (inside its
/// full-RELRO GNU_RELRO segment) is replaced, so libcef's own lookups of the redirected PulseAudio names return the owner's
/// replacements, answered by <see cref="PulseRedirection"/>, and every other lookup goes to the real dlsym; its snd_pcm_*
/// JUMP_SLOTs redirect playback pcms into the mixer (<see cref="AlsaRedirection"/>). Only libcef.so's own imports change;
/// DENICE's own libpulse and libasound calls keep their own bindings and reach the real libraries. Both lead into the
/// shared <see cref="BrowserMixer"/>, played by DENICE's own output (chosen where the mixer is registered,
/// <see cref="Registration.Register"/>). The owner installs the redirection once per process.
/// </summary>
internal sealed class LinuxBrowserAudioRedirection : IBrowserAudioRedirection
{
    /// <summary>Initializes a new instance of the <see cref="LinuxBrowserAudioRedirection"/> class; made only in
    /// <see cref="Registration.Register"/>.</summary>
    internal LinuxBrowserAudioRedirection()
    {
    }

    /// <inheritdoc />
    public int OpenStreams => ServiceLookup.Get<IPulseRedirection>().OpenStreams + ServiceLookup.Get<IAlsaRedirection>().OpenStreams;

    /// <inheritdoc />
    public void Install(IMixer core, TimeProvider clock)
    {
        // The redirections feed the registered mixer core, which is the core given here.
        ArgumentNullException.ThrowIfNull(core);
        PatchedImage cef = ServiceLookup.Get<IPulseRedirectionHost>().Install("/libcef.so", ServiceLookup.Get<IPulseRedirection>(), ServiceLookup.Get<IAlsaRedirection>(), PulseRedirection.Pacing);
        ServiceLookup.Get<IAudioTrace>().Note($"{cef.Path}: {cef.JumpSlotCount} JUMP_SLOTs, {cef.Layout}, snd_* slots {cef.ImportNames.Count(name => name.StartsWith("snd_", StringComparison.Ordinal))}");
        foreach (string patch in cef.PatchNotes)
        {
            ServiceLookup.Get<IAudioTrace>().Note(patch);
        }
    }
}
