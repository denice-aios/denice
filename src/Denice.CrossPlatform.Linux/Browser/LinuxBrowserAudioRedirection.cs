// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux browser-audio redirection, installed after CefRuntime.Load and before CefRuntime.Initialize: libcef.so's dlsym
/// JUMP_SLOT (inside its full-RELRO GNU_RELRO segment) is replaced, so libcef's own lookups of the redirected PulseAudio
/// names return the PulseAudio owner's replacements, answered by <see cref="PulseRedirection"/>, and every other lookup
/// goes to the real dlsym; its snd_pcm_* JUMP_SLOTs redirect playback handles into the mixer
/// (<see cref="AlsaRedirection"/>). Only libcef.so's own imports change; DENICE's own libpulse and libasound calls keep
/// their own bindings and reach the real libraries. Both lead into the shared <see cref="BrowserMixer"/>, played by
/// DENICE's own output (chosen where the mixer is registered, <see cref="Registration.Register"/>). The owners install each redirection once per process.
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
    public void Install(MixerCore core, TimeProvider clock)
    {
        // The redirections feed the registered mixer core, which is the core given here.
        ArgumentNullException.ThrowIfNull(core);
        ElfJumpSlots cef = ElfJumpSlots.Find("/libcef.so");
        AudioTrace.Note($"{cef.Path}: {cef.Count} JUMP_SLOTs, load bias 0x{cef.BaseAddress:x}, GNU_RELRO 0x{cef.RelroStart:x}-0x{cef.RelroEnd:x}, snd_* slots {cef.Names.Count(name => name.StartsWith("snd_", StringComparison.Ordinal))}");
        ServiceLookup.Get<IPulseRedirection>().Install(cef);
        ServiceLookup.Get<IAlsaRedirection>().Install(cef);
    }
}
