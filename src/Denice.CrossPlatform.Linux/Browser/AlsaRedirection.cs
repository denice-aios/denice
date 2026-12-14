// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Chromium's ALSA output, used when no PulseAudio-compatible server answers (windows-linux-audio-proof.md, ALSA stage),
/// answered with no pointers: the replacements in libcef.so's snd_pcm_* JUMP_SLOTs are the ALSA owner's
/// (<see cref="IAlsaRedirectionHost"/>). snd_pcm_open for playback returns a DENICE <see cref="AlsaPlaybackStream"/> handle
/// that never reaches libasound, and the measured sequence (set_params, drop, prepare, avail_update, writei, state, delay,
/// recover, drain, close) is answered from its queue. Capture handles and every call on a handle DENICE did not open go to
/// the real libasound; device listing is not patched.
/// </summary>
internal sealed class AlsaRedirection : IAlsaRedirection
{
    private const int Invalid = -22;
    private const int Again = -11;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, nint> _originals = new(StringComparer.Ordinal);
    private readonly Dictionary<nint, AlsaPlaybackStream> _streams = [];

    /// <summary>Initializes a new instance of the <see cref="AlsaRedirection"/> class; made only in
    /// <see cref="Registration.Register"/>. <see cref="Install"/> installs it with the owner.</summary>
    internal AlsaRedirection()
    {
    }

    /// <inheritdoc />
    public int OpenStreams
    {
        get
        {
            lock (_gate)
            {
                return _streams.Count;
            }
        }
    }

    /// <inheritdoc />
    public nint Original(string name)
    {
        lock (_gate)
        {
            return _originals[name];
        }
    }

    /// <inheritdoc />
    public nint OpenPlayback(string device, int mode)
    {
        var playback = new AlsaPlaybackStream(device);
        lock (_gate)
        {
            _streams[playback.Handle] = playback;
        }

        AudioTrace.OwnHandle(playback.Pcm);
        AudioTrace.Call(playback.Pcm, "open", $"{device},playback,mode={mode}");
        AudioTrace.Count("redirected ALSA playback opens");
        AudioTrace.Note($"snd_pcm_open {device} playback mode={mode} -> DENICE handle 0x{playback.Handle:x}");
        return playback.Handle;
    }

    /// <inheritdoc />
    public void CaptureOpened(string device, int mode, int result, nint pcm)
    {
        AudioTrace.Note($"snd_pcm_open {device} capture mode={mode} -> {result} (real libasound)");
        if (result == 0)
        {
            Trace(pcm, "open", $"{device},capture");
        }
    }

    /// <inheritdoc />
    public bool Holds(nint pcm) => Find(pcm) is not null;

    /// <inheritdoc />
    public int? SetParams(nint pcm, int format, int access, uint channels, uint rate, int resample, uint latency)
    {
        Trace(pcm, "set_params", $"format={format},access={access},channels={channels},rate={rate},resample={resample},latency={latency}us");
        if (Find(pcm) is not { } stream)
        {
            return null;
        }

        if (!stream.Configure(format, access, channels, rate, latency))
        {
            Report($"A redirected ALSA stream asked for format {format}, access {access}, {channels} channels at {rate} Hz, which DENICE does not convert.");
            return Invalid;
        }

        _ = ServiceLookup.Get<IMixer>().Register(stream.MixerHandle);
        AudioTrace.Note($"redirected ALSA stream 0x{pcm:x}: buffer {stream.BufferFrames} frames");
        return 0;
    }

    /// <inheritdoc />
    public int? Control(nint pcm, string call)
    {
        Trace(pcm, call);
        if (Find(pcm) is not { } stream)
        {
            return null;
        }

        switch (call)
        {
            case "prepare":
                stream.State = AlsaPlaybackStream.Prepared;
                return 0;
            case "drop":
                stream.Ring.RequestFlush();
                stream.State = AlsaPlaybackStream.Setup;
                return 0;
            case "start":
                stream.State = AlsaPlaybackStream.Running;
                return 0;
            case "state":
                return stream.State;
            default:
                // drain is non-blocking (what is queued still plays, as the mixer keeps pulling a running handle); resume
                // has nothing to resume.
                return 0;
        }
    }

    /// <inheritdoc />
    public int? Close(nint pcm)
    {
        Trace(pcm, "close", string.Empty);
        AlsaPlaybackStream? stream = null;
        try
        {
            lock (_gate)
            {
                _ = _streams.Remove(pcm, out stream);
            }

            if (stream is null)
            {
                return null;
            }

            ServiceLookup.Get<IMixer>().Unregister(stream.MixerHandle);
            AudioTrace.Note($"closed redirected ALSA stream 0x{pcm:x}: frames written {stream.FramesWritten}, mixed {stream.Ring.Mixed}, underruns {stream.Ring.Underruns}");
            return 0;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return 0;
        }
        finally
        {
            stream?.Dispose();
        }
    }

    /// <inheritdoc />
    public long? Available(nint pcm)
    {
        Trace(pcm, "avail_update");
        return Find(pcm)?.Available;
    }

    /// <inheritdoc />
    public int? FrameBytes(nint pcm)
    {
        Trace(pcm, "writei");
        return Find(pcm)?.FrameBytes;
    }

    /// <inheritdoc />
    public long Write(nint pcm, ReadOnlySpan<byte> interleaved, long frames)
    {
        try
        {
            AlsaPlaybackStream stream = Find(pcm) ?? throw new InvalidOperationException($"DENICE holds no ALSA handle 0x{pcm:x}.");
            long taken = stream.Write(interleaved, frames);
            AudioTrace.Count("alsa frames redirected", taken);
            return taken > 0 ? taken : Again;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return Invalid;
        }
    }

    /// <inheritdoc />
    public long? Delay(nint pcm)
    {
        Trace(pcm, "delay");
        return Find(pcm)?.Delay;
    }

    /// <inheritdoc />
    public int? Recover(nint pcm, int error)
    {
        Trace(pcm, "recover", $"{error}");
        if (Find(pcm) is not { } stream)
        {
            return null;
        }

        stream.State = AlsaPlaybackStream.Prepared;
        return 0;
    }

    /// <inheritdoc />
    public bool TryGetParams(nint pcm, out ulong bufferFrames, out ulong periodFrames)
    {
        bufferFrames = 0;
        periodFrames = 0;
        if (Find(pcm) is not { } stream)
        {
            return false;
        }

        bufferFrames = (ulong)stream.BufferFrames;
        periodFrames = AlsaPlaybackStream.PeriodFrames;
        return true;
    }

    /// <inheritdoc />
    public int Refuse(nint pcm, string call)
    {
        // The hw/sw parameter path was not in Chromium's measured sequence; on a DENICE handle it is refused, not emulated.
        Trace(pcm, call + " refused");
        Report($"Chromium called {call} on a redirected ALSA handle; DENICE answers only the measured snd_pcm_set_params sequence.");
        return Invalid;
    }

    /// <inheritdoc />
    public void Install(ElfJumpSlots cef)
    {
        ArgumentNullException.ThrowIfNull(cef);
        IReadOnlyDictionary<string, nint> replacements = ServiceLookup.Get<IAlsaRedirectionHost>().Redirect(this);
        foreach (KeyValuePair<string, nint> replacement in replacements.Where(replacement => cef.Slot(replacement.Key) != 0))
        {
            nint original = cef.Patch(replacement.Key, replacement.Value);
            lock (_gate)
            {
                _originals[replacement.Key] = original;
            }
        }
    }

    // Traces one call on a pcm. The handle is made only when the probe is on, so a normal run allocates nothing here.
    private static void Trace(nint pcm, string call, string? detail = null)
    {
        if (AudioTrace.IsOn)
        {
            AudioTrace.Call(new AlsaPcm(pcm), call, detail);
        }
    }

    // Traces one call on a pcm with its arguments, which are formatted only when the probe is on.
    private static void Trace(nint pcm, string call, ref TraceText detail)
    {
        if (AudioTrace.IsOn)
        {
            AudioTrace.Call(new AlsaPcm(pcm), call, ref detail);
        }
    }

    private static bool Record(Exception error) => ServiceLookup.Get<IMixer>().Failures.Record(CallbackSites.Redirection, error);

    private static void Report(string message) => _ = ServiceLookup.Get<IMixer>().Failures.Record(CallbackSites.Redirection, new RedirectionException(message));

    private AlsaPlaybackStream? Find(nint pcm)
    {
        lock (_gate)
        {
            return _streams.GetValueOrDefault(pcm);
        }
    }
}
