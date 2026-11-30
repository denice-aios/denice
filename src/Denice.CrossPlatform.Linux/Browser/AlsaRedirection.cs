// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Chromium's ALSA output, used when no PulseAudio-compatible server answers (windows-linux-audio-proof.md, ALSA stage).
/// libcef.so's snd_pcm_* JUMP_SLOTs are replaced: snd_pcm_open for playback returns a DENICE
/// <see cref="AlsaPlaybackStream"/> token that never reaches libasound, and the measured sequence (set_params, drop,
/// prepare, avail_update, writei, state, delay, recover, drain, close) is answered from its queue. Capture handles and every
/// call on a handle DENICE did not open go to the real libasound; device listing is not patched.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: ALSA replacements exchange unmanaged PCM handles and buffers.")]
internal static unsafe class AlsaRedirection
{
    private const int Invalid = -22;
    private const int Again = -11;
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, nint> Originals = new(StringComparer.Ordinal);
    private static readonly Dictionary<nint, AlsaPlaybackStream> Streams = [];
    private static readonly GCHandle DefaultName = GCHandle.Alloc("default\0"u8.ToArray(), GCHandleType.Pinned);
    private static MixerCore? mixer;

    /// <summary>Gets the DENICE playback handles open now.</summary>
    internal static int OpenStreams
    {
        get
        {
            lock (Gate)
            {
                return Streams.Count;
            }
        }
    }

    /// <summary>Gets the replacement function for each redirected snd_pcm_* name.</summary>
    internal static IReadOnlyDictionary<string, nint> Replacements { get; } = new Dictionary<string, nint>(StringComparer.Ordinal)
    {
        ["snd_pcm_open"] = (nint)(delegate* unmanaged<nint*, byte*, int, int, int>)&Open,
        ["snd_pcm_set_params"] = (nint)(delegate* unmanaged<nint, int, int, uint, uint, int, uint, int>)&SetParams,
        ["snd_pcm_prepare"] = (nint)(delegate* unmanaged<nint, int>)&Prepare,
        ["snd_pcm_drop"] = (nint)(delegate* unmanaged<nint, int>)&Drop,
        ["snd_pcm_drain"] = (nint)(delegate* unmanaged<nint, int>)&Drain,
        ["snd_pcm_start"] = (nint)(delegate* unmanaged<nint, int>)&Start,
        ["snd_pcm_resume"] = (nint)(delegate* unmanaged<nint, int>)&Resume,
        ["snd_pcm_close"] = (nint)(delegate* unmanaged<nint, int>)&CloseHandle,
        ["snd_pcm_state"] = (nint)(delegate* unmanaged<nint, int>)&State,
        ["snd_pcm_avail_update"] = (nint)(delegate* unmanaged<nint, long>)&AvailUpdate,
        ["snd_pcm_writei"] = (nint)(delegate* unmanaged<nint, nint, ulong, long>)&WriteInterleaved,
        ["snd_pcm_readi"] = (nint)(delegate* unmanaged<nint, nint, ulong, long>)&ReadInterleaved,
        ["snd_pcm_delay"] = (nint)(delegate* unmanaged<nint, long*, int>)&Delay,
        ["snd_pcm_recover"] = (nint)(delegate* unmanaged<nint, int, int, int>)&Recover,
        ["snd_pcm_name"] = (nint)(delegate* unmanaged<nint, byte*>)&Name,
        ["snd_pcm_get_params"] = (nint)(delegate* unmanaged<nint, ulong*, ulong*, int>)&GetParams,
        ["snd_pcm_hw_params_any"] = (nint)(delegate* unmanaged<nint, nint, int>)&HwParamsAny,
        ["snd_pcm_hw_params"] = (nint)(delegate* unmanaged<nint, nint, int>)&HwParams,
        ["snd_pcm_sw_params_current"] = (nint)(delegate* unmanaged<nint, nint, int>)&SwParamsCurrent,
        ["snd_pcm_sw_params"] = (nint)(delegate* unmanaged<nint, nint, int>)&SwParams,
        ["snd_pcm_hw_params_set_access"] = (nint)(delegate* unmanaged<nint, nint, nint, int>)&SetAccess,
        ["snd_pcm_hw_params_set_format"] = (nint)(delegate* unmanaged<nint, nint, nint, int>)&SetFormat,
        ["snd_pcm_hw_params_set_channels"] = (nint)(delegate* unmanaged<nint, nint, nint, int>)&SetChannels,
        ["snd_pcm_hw_params_set_rate_resample"] = (nint)(delegate* unmanaged<nint, nint, nint, int>)&SetRateResample,
        ["snd_pcm_hw_params_test_format"] = (nint)(delegate* unmanaged<nint, nint, nint, int>)&TestFormat,
        ["snd_pcm_hw_params_set_buffer_size_near"] = (nint)(delegate* unmanaged<nint, nint, nint, int>)&SetBufferSizeNear,
        ["snd_pcm_sw_params_set_avail_min"] = (nint)(delegate* unmanaged<nint, nint, nint, int>)&SetAvailMin,
        ["snd_pcm_sw_params_set_start_threshold"] = (nint)(delegate* unmanaged<nint, nint, nint, int>)&SetStartThreshold,
        ["snd_pcm_hw_params_set_rate_near"] = (nint)(delegate* unmanaged<nint, nint, nint, nint, int>)&SetRateNear,
        ["snd_pcm_hw_params_set_period_size_near"] = (nint)(delegate* unmanaged<nint, nint, nint, nint, int>)&SetPeriodSizeNear,
    };

    /// <summary>Replaces libcef.so's snd_pcm_* slots that are present.</summary>
    /// <param name="cef">libcef.so's slots.</param>
    /// <param name="target">The mixer that pulls every redirected playback handle.</param>
    internal static void Install(ElfJumpSlots cef, MixerCore target)
    {
        ArgumentNullException.ThrowIfNull(cef);
        UseMixer(target);
        foreach (KeyValuePair<string, nint> replacement in Replacements.Where(replacement => cef.Slot(replacement.Key) != 0))
        {
            Originals[replacement.Key] = cef.Patch(replacement.Key, replacement.Value);
        }
    }

    /// <summary>Sets the mixer that pulls every redirected playback handle.</summary>
    /// <param name="target">The started mixer core.</param>
    internal static void UseMixer(MixerCore target) => mixer = target ?? throw new ArgumentNullException(nameof(target));

    private static nint Original(string name) => Originals[name];

    private static AlsaPlaybackStream? Find(nint pcm)
    {
        lock (Gate)
        {
            return Streams.GetValueOrDefault(pcm);
        }
    }

    private static bool Record(Exception error) => mixer is { } owner && owner.Failures.Record(CallbackSites.Redirection, error);

    private static void Report(string message) => _ = mixer?.Failures.Record(CallbackSites.Redirection, new RedirectionException(message));

    private static int Refuse(nint pcm, string call)
    {
        // The hw/sw parameter path was not in Chromium's measured sequence; on a DENICE handle it is refused, not emulated.
        AudioTrace.AlsaCall(pcm, call + " refused");
        Report($"Chromium called {call} on a redirected ALSA handle; DENICE answers only the measured snd_pcm_set_params sequence.");
        return Invalid;
    }

    private static int Control(nint pcm, string call, Func<AlsaPlaybackStream, int> own)
    {
        AudioTrace.AlsaCall(pcm, call);
        return Find(pcm) is { } stream ? own(stream) : ((delegate* unmanaged<nint, int>)Original("snd_pcm_" + call))(pcm);
    }

    private static int Guarded2(string name, nint pcm, nint first) =>
        Find(pcm) is null ? ((delegate* unmanaged<nint, nint, int>)Original(name))(pcm, first) : Refuse(pcm, name);

    private static int Guarded3(string name, nint pcm, nint first, nint second) =>
        Find(pcm) is null ? ((delegate* unmanaged<nint, nint, nint, int>)Original(name))(pcm, first, second) : Refuse(pcm, name);

    private static int Guarded4(string name, nint pcm, nint first, nint second, nint third) =>
        Find(pcm) is null ? ((delegate* unmanaged<nint, nint, nint, nint, int>)Original(name))(pcm, first, second, third) : Refuse(pcm, name);

    [UnmanagedCallersOnly]
    private static int Open(nint* pcm, byte* name, int stream, int mode)
    {
        string device = Marshal.PtrToStringUTF8((nint)name) ?? "(null)";
        if (stream != 0)
        {
            int real = ((delegate* unmanaged<nint*, byte*, int, int, int>)Original("snd_pcm_open"))(pcm, name, stream, mode);
            AudioTrace.Note($"snd_pcm_open {device} capture mode={mode} -> {real} (real libasound)");
            if (real == 0)
            {
                AudioTrace.AlsaCall(*pcm, "open", device + ",capture");
            }

            return real;
        }

        var playback = new AlsaPlaybackStream(device);
        lock (Gate)
        {
            Streams[playback.Handle] = playback;
        }

        *pcm = playback.Handle;
        AudioTrace.AlsaDeniceHandle(playback.Handle);
        AudioTrace.AlsaCall(playback.Handle, "open", $"{device},playback,mode={mode}");
        AudioTrace.Count("redirected ALSA playback opens");
        AudioTrace.Note($"snd_pcm_open {device} playback mode={mode} -> DENICE handle 0x{playback.Handle:x}");
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int SetParams(nint pcm, int format, int access, uint channels, uint rate, int resample, uint latency)
    {
        AudioTrace.AlsaCall(pcm, "set_params", $"format={format},access={access},channels={channels},rate={rate},resample={resample},latency={latency}us");
        if (Find(pcm) is not { } stream)
        {
            return ((delegate* unmanaged<nint, int, int, uint, uint, int, uint, int>)Original("snd_pcm_set_params"))(pcm, format, access, channels, rate, resample, latency);
        }

        if (!stream.Configure(format, access, channels, rate, latency))
        {
            Report($"A redirected ALSA stream asked for format {format}, access {access}, {channels} channels at {rate} Hz, which DENICE does not convert.");
            return Invalid;
        }

        mixer?.Register(stream);
        AudioTrace.Note($"redirected ALSA stream 0x{pcm:x}: buffer {stream.BufferFrames} frames");
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int Prepare(nint pcm) => Control(pcm, "prepare", stream =>
    {
        stream.State = AlsaPlaybackStream.Prepared;
        return 0;
    });

    [UnmanagedCallersOnly]
    private static int Drop(nint pcm) => Control(pcm, "drop", stream =>
    {
        stream.Ring.RequestFlush();
        stream.State = AlsaPlaybackStream.Setup;
        return 0;
    });

    [UnmanagedCallersOnly]
    private static int Drain(nint pcm) => Control(pcm, "drain", stream =>
    {
        // Non-blocking: what is queued still plays, as the mixer keeps pulling a running handle.
        return 0;
    });

    [UnmanagedCallersOnly]
    private static int Start(nint pcm) => Control(pcm, "start", stream =>
    {
        stream.State = AlsaPlaybackStream.Running;
        return 0;
    });

    [UnmanagedCallersOnly]
    private static int Resume(nint pcm) => Control(pcm, "resume", stream => 0);

    [UnmanagedCallersOnly]
    private static int State(nint pcm) => Control(pcm, "state", stream => stream.State);

    [UnmanagedCallersOnly]
    private static int CloseHandle(nint pcm)
    {
        AudioTrace.AlsaCall(pcm, "close", string.Empty);
        AlsaPlaybackStream? stream = null;
        try
        {
            lock (Gate)
            {
                _ = Streams.Remove(pcm, out stream);
            }

            if (stream is null)
            {
                return ((delegate* unmanaged<nint, int>)Original("snd_pcm_close"))(pcm);
            }

            mixer?.Unregister(stream);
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

    [UnmanagedCallersOnly]
    private static long AvailUpdate(nint pcm)
    {
        AudioTrace.AlsaCall(pcm, "avail_update");
        return Find(pcm) is { } stream ? stream.Available : ((delegate* unmanaged<nint, long>)Original("snd_pcm_avail_update"))(pcm);
    }

    [UnmanagedCallersOnly]
    private static long WriteInterleaved(nint pcm, nint buffer, ulong frames)
    {
        AudioTrace.AlsaCall(pcm, "writei");
        if (Find(pcm) is not { } stream)
        {
            return ((delegate* unmanaged<nint, nint, ulong, long>)Original("snd_pcm_writei"))(pcm, buffer, frames);
        }

        try
        {
            long taken = stream.Write(buffer, (long)frames);
            AudioTrace.Count("alsa frames redirected", taken);
            return taken > 0 ? taken : Again;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
            return Invalid;
        }
    }

    [UnmanagedCallersOnly]
    private static long ReadInterleaved(nint pcm, nint buffer, ulong frames) =>
        Find(pcm) is null ? ((delegate* unmanaged<nint, nint, ulong, long>)Original("snd_pcm_readi"))(pcm, buffer, frames) : Refuse(pcm, "snd_pcm_readi");

    [UnmanagedCallersOnly]
    private static int Delay(nint pcm, long* delay)
    {
        AudioTrace.AlsaCall(pcm, "delay");
        if (Find(pcm) is not { } stream)
        {
            return ((delegate* unmanaged<nint, long*, int>)Original("snd_pcm_delay"))(pcm, delay);
        }

        *delay = stream.Delay;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int Recover(nint pcm, int error, int silent)
    {
        AudioTrace.AlsaCall(pcm, "recover", error.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (Find(pcm) is not { } stream)
        {
            return ((delegate* unmanaged<nint, int, int, int>)Original("snd_pcm_recover"))(pcm, error, silent);
        }

        stream.State = AlsaPlaybackStream.Prepared;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static byte* Name(nint pcm) =>
        Find(pcm) is null ? ((delegate* unmanaged<nint, byte*>)Original("snd_pcm_name"))(pcm) : (byte*)DefaultName.AddrOfPinnedObject();

    [UnmanagedCallersOnly]
    private static int GetParams(nint pcm, ulong* buffer, ulong* period)
    {
        if (Find(pcm) is not { } stream)
        {
            return ((delegate* unmanaged<nint, ulong*, ulong*, int>)Original("snd_pcm_get_params"))(pcm, buffer, period);
        }

        *buffer = (ulong)stream.BufferFrames;
        *period = AlsaPlaybackStream.PeriodFrames;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int HwParamsAny(nint pcm, nint parameters) => Guarded2("snd_pcm_hw_params_any", pcm, parameters);

    [UnmanagedCallersOnly]
    private static int HwParams(nint pcm, nint parameters) => Guarded2("snd_pcm_hw_params", pcm, parameters);

    [UnmanagedCallersOnly]
    private static int SwParamsCurrent(nint pcm, nint parameters) => Guarded2("snd_pcm_sw_params_current", pcm, parameters);

    [UnmanagedCallersOnly]
    private static int SwParams(nint pcm, nint parameters) => Guarded2("snd_pcm_sw_params", pcm, parameters);

    [UnmanagedCallersOnly]
    private static int SetAccess(nint pcm, nint parameters, nint value) => Guarded3("snd_pcm_hw_params_set_access", pcm, parameters, value);

    [UnmanagedCallersOnly]
    private static int SetFormat(nint pcm, nint parameters, nint value) => Guarded3("snd_pcm_hw_params_set_format", pcm, parameters, value);

    [UnmanagedCallersOnly]
    private static int SetChannels(nint pcm, nint parameters, nint value) => Guarded3("snd_pcm_hw_params_set_channels", pcm, parameters, value);

    [UnmanagedCallersOnly]
    private static int SetRateResample(nint pcm, nint parameters, nint value) => Guarded3("snd_pcm_hw_params_set_rate_resample", pcm, parameters, value);

    [UnmanagedCallersOnly]
    private static int TestFormat(nint pcm, nint parameters, nint value) => Guarded3("snd_pcm_hw_params_test_format", pcm, parameters, value);

    [UnmanagedCallersOnly]
    private static int SetBufferSizeNear(nint pcm, nint parameters, nint value) => Guarded3("snd_pcm_hw_params_set_buffer_size_near", pcm, parameters, value);

    [UnmanagedCallersOnly]
    private static int SetAvailMin(nint pcm, nint parameters, nint value) => Guarded3("snd_pcm_sw_params_set_avail_min", pcm, parameters, value);

    [UnmanagedCallersOnly]
    private static int SetStartThreshold(nint pcm, nint parameters, nint value) => Guarded3("snd_pcm_sw_params_set_start_threshold", pcm, parameters, value);

    [UnmanagedCallersOnly]
    private static int SetRateNear(nint pcm, nint parameters, nint value, nint direction) => Guarded4("snd_pcm_hw_params_set_rate_near", pcm, parameters, value, direction);

    [UnmanagedCallersOnly]
    private static int SetPeriodSizeNear(nint pcm, nint parameters, nint value, nint direction) => Guarded4("snd_pcm_hw_params_set_period_size_near", pcm, parameters, value, direction);
}
