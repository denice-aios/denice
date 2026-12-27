// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Chromium's ALSA output, used when no PulseAudio-compatible server answers (windows-linux-audio-proof.md, ALSA stage),
/// answered with handles and no pointers: the replacements in libcef.so's snd_pcm_* JUMP_SLOTs, the originals and the fake
/// pcm memory are the native library's ALSA owner's (installed through <see cref="IPulseRedirectionHost"/>). snd_pcm_open
/// for playback gets a DENICE pcm that never reaches libasound, answered by an <see cref="AlsaPlaybackStream"/>, and the
/// measured sequence (set_params, drop, prepare, avail_update, writei, state, delay, recover, drain, close) is answered
/// from its queue. Capture pcms and every call on a pcm DENICE did not open go to the real libasound; device listing is not
/// patched.
/// </summary>
internal sealed class AlsaRedirection : IAlsaRedirection
{
    private const int Invalid = -22;
    private const int Again = -11;
    private readonly Lock _gate = new();
    private readonly Dictionary<Handle, AlsaPlaybackStream> _streams = [];

    /// <summary>Initializes a new instance of the <see cref="AlsaRedirection"/> class; made only in
    /// <see cref="Registration.Register"/>. <see cref="LinuxBrowserAudioRedirection.Install"/> installs it with the owner.</summary>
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
    public void PlaybackOpened(Handle pcm, string device, int mode)
    {
        var playback = new AlsaPlaybackStream(pcm, device);
        lock (_gate)
        {
            _streams[pcm] = playback;
        }

        ServiceLookup.Get<IAudioTrace>().OwnHandle(pcm);
        ServiceLookup.Get<IAudioTrace>().RecordCall(pcm, "open", $"{device},playback,mode={mode}");
        ServiceLookup.Get<IAudioTrace>().Count("redirected ALSA playback opens");
        ServiceLookup.Get<IAudioTrace>().Note($"snd_pcm_open {device} playback mode={mode} -> DENICE handle {pcm}");
    }

    /// <inheritdoc />
    public void CaptureOpened(string device, int mode, int result, Handle? pcm)
    {
        ServiceLookup.Get<IAudioTrace>().Note($"snd_pcm_open {device} capture mode={mode} -> {result} (real libasound)");
        if (pcm is not null)
        {
            Trace(pcm, "open", $"{device},capture");
        }
    }

    /// <inheritdoc />
    public void PassedThrough(Handle pcm, string callName) => Trace(pcm, callName);

    /// <inheritdoc />
    public int SetParams(Handle pcm, AlsaPcmParams requested)
    {
        Trace(pcm, "set_params", $"format={requested.Format},access={requested.Access},channels={requested.Channels},rate={requested.Rate},resample={(requested.Resample ? 1 : 0)},latency={requested.LatencyMicroseconds}us");
        if (Find(pcm) is not { } stream)
        {
            return Invalid;
        }

        if (!stream.Configure(requested.Format, requested.Access, requested.Channels, requested.Rate, requested.LatencyMicroseconds))
        {
            ServiceLookup.Get<IRedirectionFailures>().Report($"A redirected ALSA stream asked for format {requested.Format}, access {requested.Access}, {requested.Channels} channels at {requested.Rate} Hz, which DENICE does not convert.");
            return Invalid;
        }

        stream.Join();
        ServiceLookup.Get<IAudioTrace>().Note($"redirected ALSA stream {pcm}: buffer {stream.BufferFrames} frames");
        return 0;
    }

    /// <inheritdoc />
    public int Control(Handle pcm, string callName)
    {
        Trace(pcm, callName);
        if (Find(pcm) is not { } stream)
        {
            return Invalid;
        }

        switch (callName)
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
    public int Close(Handle pcm)
    {
        Trace(pcm, "close", string.Empty);
        try
        {
            AlsaPlaybackStream? removed;
            lock (_gate)
            {
                _ = _streams.Remove(pcm, out removed);
            }

            // Disposed inside the guard, so a failure leaving the mixer is recorded, never thrown into Chromium.
            using (removed)
            {
                if (removed is null)
                {
                    return Invalid;
                }

                // Out of the mix first, so the counts noted are final.
                removed.Leave();
                ServiceLookup.Get<IAudioTrace>().Note($"closed redirected ALSA stream {pcm}: frames written {removed.FramesWritten}, mixed {removed.Ring.Mixed}, underruns {removed.Ring.Underruns}");
                return 0;
            }
        }
        catch (Exception error) when (ServiceLookup.Get<IRedirectionFailures>().Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return 0;
        }
    }

    /// <inheritdoc />
    public long Available(Handle pcm)
    {
        Trace(pcm, "avail_update");
        return Find(pcm)?.Available ?? Invalid;
    }

    /// <inheritdoc />
    public long Write(Handle pcm, ReadOnlySpan<byte> interleaved, long frames)
    {
        Trace(pcm, "writei");
        try
        {
            AlsaPlaybackStream stream = Find(pcm) ?? throw new InvalidOperationException($"DENICE holds no ALSA handle {pcm}.");
            long taken = stream.Write(interleaved, frames);
            ServiceLookup.Get<IAudioTrace>().Count("alsa frames redirected", taken);
            return taken > 0 ? taken : Again;
        }
        catch (Exception error) when (ServiceLookup.Get<IRedirectionFailures>().Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return Invalid;
        }
    }

    /// <inheritdoc />
    public long Delay(Handle pcm)
    {
        Trace(pcm, "delay");
        return Find(pcm)?.Delay ?? Invalid;
    }

    /// <inheritdoc />
    public int Recover(Handle pcm, int failure)
    {
        Trace(pcm, "recover", $"{failure}");
        if (Find(pcm) is not { } stream)
        {
            return Invalid;
        }

        stream.State = AlsaPlaybackStream.Prepared;
        return 0;
    }

    /// <inheritdoc />
    public AlsaBufferSizes BufferSizes(Handle pcm) =>
        Find(pcm) is { } stream ? new AlsaBufferSizes((ulong)stream.BufferFrames, AlsaPlaybackStream.PeriodFrames) : default;

    /// <inheritdoc />
    public int Refuse(Handle pcm, string callName)
    {
        // The hw/sw parameter path was not in Chromium's measured sequence; on a DENICE pcm it is refused, not emulated.
        Trace(pcm, callName + " refused");
        ServiceLookup.Get<IRedirectionFailures>().Report($"Chromium called {callName} on a redirected ALSA handle; DENICE answers only the measured snd_pcm_set_params sequence.");
        return Invalid;
    }

    /// <inheritdoc />
    public bool Failed(Exception failure) => ServiceLookup.Get<IRedirectionFailures>().RecordOwner(failure);

    // Traces one call on a pcm, only when the probe is on.
    private static void Trace(Handle pcm, string call, string? detail = null)
    {
        if (ServiceLookup.Get<IAudioTrace>().IsOn)
        {
            ServiceLookup.Get<IAudioTrace>().RecordCall(pcm, call, detail);
        }
    }

    // Traces one call on a pcm with its arguments, which are formatted only when the probe is on.
    private static void Trace(Handle pcm, string call, ref TraceText detail)
    {
        if (ServiceLookup.Get<IAudioTrace>().IsOn)
        {
            ServiceLookup.Get<IAudioTrace>().RecordCall(pcm, call, ref detail);
        }
    }

    private AlsaPlaybackStream? Find(Handle pcm)
    {
        lock (_gate)
        {
            return _streams.GetValueOrDefault(pcm);
        }
    }
}
