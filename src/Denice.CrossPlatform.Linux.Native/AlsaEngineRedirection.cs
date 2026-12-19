// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The ALSA redirection's own bookkeeping, between the owner's replacements (<see cref="AlsaPcm"/>) and the pointer-free
/// <see cref="IAlsaRedirectionTarget"/>: the original function each patched slot held, and each pcm the engine opened
/// through the patched <c>snd_pcm_open</c>, with its handle, whether DENICE owns it, and its frame size. A replacement asks
/// it with the engine's pointers; a member that returns null (or false) leaves the call to the original function. A call
/// on a capture pcm is reported to the target as passed through; a pcm never seen opened is not reported. It makes no
/// native call of its own: the fake pcm memory is the owner's, and the sample format's width comes from the owner.
/// </summary>
internal sealed class AlsaEngineRedirection
{
    private readonly Lock _gate = new();
    private readonly Func<int, int> _physicalWidth;
    private readonly Dictionary<string, nint> _originals = new(StringComparer.Ordinal);
    private readonly Dictionary<nint, AlsaEnginePcmState> _pcms = [];

    /// <summary>Initializes a new instance of the <see cref="AlsaEngineRedirection"/> class.</summary>
    /// <param name="target">What answers the redirected calls.</param>
    /// <param name="physicalWidth">The bits one sample of an SND_PCM_FORMAT_* takes in memory, or a negative error.</param>
    internal AlsaEngineRedirection(IAlsaRedirectionTarget target, Func<int, int> physicalWidth)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(physicalWidth);
        Target = target;
        _physicalWidth = physicalWidth;
    }

    /// <summary>Gets what answers the redirected calls.</summary>
    internal IAlsaRedirectionTarget Target { get; }

    /// <summary>Patches each slot the image has for a replacement and keeps the original it held.</summary>
    /// <param name="image">The image's jump slots.</param>
    /// <param name="replacements">The replacement for each redirected name.</param>
    /// <returns>The names patched.</returns>
    internal IReadOnlyCollection<string> Patch(ElfJumpSlots image, IReadOnlyDictionary<string, nint> replacements)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(replacements);
        var patched = new List<string>();
        foreach (KeyValuePair<string, nint> replacement in replacements.Where(replacement => image.Slot(replacement.Key) != 0))
        {
            nint original = image.Patch(replacement.Key, replacement.Value);
            lock (_gate)
            {
                _originals[replacement.Key] = original;
            }

            patched.Add(replacement.Key);
        }

        return patched;
    }

    /// <summary>Gets the original function a patched slot held.</summary>
    /// <param name="name">The snd_pcm_* name.</param>
    /// <returns>The original function.</returns>
    /// <exception cref="KeyNotFoundException">The slot was not patched.</exception>
    internal nint Original(string name)
    {
        lock (_gate)
        {
            return _originals[name];
        }
    }

    /// <summary>
    /// The engine opened a playback pcm: the owner's fake pcm, which this redirection answers entirely. When the target
    /// fails to take it, the pcm is forgotten again before the failure goes on, so the owner can free it.
    /// </summary>
    /// <param name="pcm">The fake pcm the engine receives.</param>
    /// <param name="device">The device name.</param>
    /// <param name="mode">The open mode.</param>
    internal void PlaybackOpened(nint pcm, string device, int mode)
    {
        var state = new AlsaEnginePcmState(new AlsaEnginePcm(pcm), owned: true);
        lock (_gate)
        {
            _pcms[pcm] = state;
        }

        try
        {
            Target.PlaybackOpened(state.Handle, device, mode);
        }
        catch
        {
            lock (_gate)
            {
                _ = _pcms.Remove(pcm);
            }

            throw;
        }
    }

    /// <summary>The original library opened a capture pcm for the engine.</summary>
    /// <param name="device">The device name.</param>
    /// <param name="mode">The open mode.</param>
    /// <param name="result">The original's result.</param>
    /// <param name="pcm">The pcm, when the result is zero.</param>
    internal void CaptureOpened(string device, int mode, int result, nint pcm)
    {
        AlsaEnginePcm? handle = null;
        if (result == 0)
        {
            handle = new AlsaEnginePcm(pcm);
            lock (_gate)
            {
                _pcms[pcm] = new AlsaEnginePcmState(handle, owned: false);
            }
        }

        Target.CaptureOpened(device, mode, result, handle);
    }

    /// <summary>Gets a value indicating whether a pcm is DENICE's own; every call on another reaches the original.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>Whether the pcm is DENICE's.</returns>
    internal bool Holds(nint pcm) => Find(pcm) is { Owned: true };

    /// <summary><c>snd_pcm_set_params</c>; on success the pcm's frame size is the format's physical width times the channels.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="format">The SND_PCM_FORMAT_*.</param>
    /// <param name="access">The SND_PCM_ACCESS_*.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="rate">The rate.</param>
    /// <param name="resample">Whether resampling is allowed.</param>
    /// <param name="latency">The latency in microseconds.</param>
    /// <returns>The result, or null for the original.</returns>
    internal int? SetParams(nint pcm, int format, int access, uint channels, uint rate, int resample, uint latency)
    {
        if (Owned(pcm, "set_params") is not { } state)
        {
            return null;
        }

        int result = Target.SetParams(state.Handle, new AlsaPcmParams(format, access, channels, rate, resample != 0, latency));
        if (result == 0)
        {
            state.FrameBytes = Math.Max(0, _physicalWidth(format)) / 8 * (int)channels;
        }

        return result;
    }

    /// <summary>One of the measured control calls: prepare, drop, drain, start, resume, state.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="call">The call, without the snd_pcm_ prefix.</param>
    /// <returns>The result, or null for the original.</returns>
    internal int? Control(nint pcm, string call) => Owned(pcm, call) is { } state ? Target.Control(state.Handle, call) : null;

    /// <summary><c>snd_pcm_close</c>: the pcm is forgotten; the owner frees a DENICE pcm's memory after.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>The result for a DENICE pcm, or null for the original.</returns>
    internal int? Close(nint pcm)
    {
        AlsaEnginePcmState? state = Owned(pcm, "close");
        lock (_gate)
        {
            _ = _pcms.Remove(pcm);
        }

        return state is null ? null : Target.Close(state.Handle);
    }

    /// <summary><c>snd_pcm_avail_update</c>.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>The frames free, or null for the original.</returns>
    internal long? Available(nint pcm) => Owned(pcm, "avail_update") is { } state ? Target.Available(state.Handle) : null;

    /// <summary>The bytes one interleaved frame of a DENICE pcm takes, before <c>snd_pcm_writei</c>; zero before set_params.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>The bytes per frame, or null for the original.</returns>
    internal int? FrameBytes(nint pcm) => Owned(pcm, "writei")?.FrameBytes;

    /// <summary><c>snd_pcm_writei</c> on a DENICE pcm.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="interleaved">The offered frames, in place.</param>
    /// <param name="frames">The frames offered.</param>
    /// <returns>The frames taken, or a negative error.</returns>
    internal long Write(nint pcm, ReadOnlySpan<byte> interleaved, long frames) => Target.Write(Held(pcm), interleaved, frames);

    /// <summary><c>snd_pcm_delay</c>.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>The delay in frames, or null for the original.</returns>
    internal long? Delay(nint pcm) => Owned(pcm, "delay") is { } state ? Target.Delay(state.Handle) : null;

    /// <summary><c>snd_pcm_recover</c>.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="error">The error to recover from.</param>
    /// <returns>The result, or null for the original.</returns>
    internal int? Recover(nint pcm, int error) => Owned(pcm, "recover") is { } state ? Target.Recover(state.Handle, error) : null;

    /// <summary><c>snd_pcm_get_params</c>.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="bufferFrames">The buffer size.</param>
    /// <param name="periodFrames">The period size.</param>
    /// <returns>Whether the pcm is DENICE's; otherwise the original answers.</returns>
    internal bool TryGetParams(nint pcm, out ulong bufferFrames, out ulong periodFrames)
    {
        bufferFrames = 0;
        periodFrames = 0;
        if (Find(pcm) is not { Owned: true } state)
        {
            return false;
        }

        AlsaBufferSizes sizes = Target.BufferSizes(state.Handle);
        bufferFrames = sizes.BufferFrames;
        periodFrames = sizes.PeriodFrames;
        return true;
    }

    /// <summary>Refuses a call that was not in the engine's measured sequence on a DENICE pcm.</summary>
    /// <param name="pcm">The pcm, which <see cref="Holds"/> said is DENICE's.</param>
    /// <param name="call">The full snd_pcm_* name.</param>
    /// <returns>The error the engine receives.</returns>
    internal int Refuse(nint pcm, string call) => Target.Refuse(Held(pcm), call);

    private AlsaEnginePcmState? Find(nint pcm)
    {
        lock (_gate)
        {
            return _pcms.GetValueOrDefault(pcm);
        }
    }

    private AlsaEnginePcm Held(nint pcm) => Find(pcm) is { Owned: true } state ? state.Handle : new AlsaEnginePcm(pcm);

    // A DENICE pcm, or null; a capture pcm's call is reported as passed through to the original.
    private AlsaEnginePcmState? Owned(nint pcm, string call)
    {
        AlsaEnginePcmState? state = Find(pcm);
        if (state is { Owned: false })
        {
            Target.PassedThrough(state.Handle, call);
            return null;
        }

        return state;
    }
}
