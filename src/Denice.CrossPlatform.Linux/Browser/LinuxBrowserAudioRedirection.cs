// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;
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
/// DENICE's own output (<see cref="LinuxBrowserAudioMixer"/>). The owners install each redirection once per process.
/// </summary>
internal sealed class LinuxBrowserAudioRedirection : IBrowserAudioRedirection
{
    private PulseRedirection? _pulse;
    private AlsaRedirection? _alsa;

    private LinuxBrowserAudioRedirection()
    {
    }

    /// <inheritdoc />
    public int OpenStreams => (_pulse?.OpenStreams ?? 0) + (_alsa?.OpenStreams ?? 0);

    /// <inheritdoc />
    public void Install(MixerCore core, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(core);
        IImagePatcher patcher = LinuxImagePatcher.Shared;
        ElfJumpSlots cef = ElfJumpSlots.Find(patcher, "/libcef.so");
        AudioTrace.Note($"{cef.Path}: {cef.Count} JUMP_SLOTs, load bias 0x{cef.BaseAddress:x}, GNU_RELRO 0x{cef.RelroStart:x}-0x{cef.RelroEnd:x}, snd_* slots {cef.Names.Count(name => name.StartsWith("snd_", StringComparison.Ordinal))}");
        _pulse = new PulseRedirection(PulseAudio.RedirectionHost, core);
        patcher.RedirectSymbolLookups(_pulse, replacement => cef.Patch("dlsym", replacement));
        _alsa = new AlsaRedirection(AlsaPcm.RedirectionHost, core);
        _alsa.Install(cef);
    }

    /// <summary>Creates the redirection.</summary>
    /// <returns>The redirection.</returns>
    internal static IBrowserAudioRedirection Create() => new LinuxBrowserAudioRedirection();
}
