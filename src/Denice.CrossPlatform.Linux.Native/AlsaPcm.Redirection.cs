// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The browser engine's redirected <c>snd_pcm_*</c> calls (<see cref="IAlsaRedirectionHost"/>): the replacement functions
/// put in the engine's import slots. Each replacement only translates its arguments and asks the
/// <see cref="IAlsaRedirectionTarget"/>; a call the target leaves alone goes to the original function the slot held.
/// </summary>
internal sealed unsafe partial class AlsaPcm
{
    private const int HandleBytes = 16;
    private static readonly GCHandle DefaultName = GCHandle.Alloc("default\0"u8.ToArray(), GCHandleType.Pinned);
    private static IAlsaRedirectionTarget? redirection;

    private static IReadOnlyDictionary<string, nint> Replacements { get; } = new Dictionary<string, nint>(StringComparer.Ordinal)
    {
        ["snd_pcm_open"] = (nint)(delegate* unmanaged<nint*, byte*, int, int, int>)&Open,
        ["snd_pcm_set_params"] = (nint)(delegate* unmanaged<nint, int, int, uint, uint, int, uint, int>)&SetParamsReplacement,
        ["snd_pcm_prepare"] = (nint)(delegate* unmanaged<nint, int>)&Prepare,
        ["snd_pcm_drop"] = (nint)(delegate* unmanaged<nint, int>)&DropReplacement,
        ["snd_pcm_drain"] = (nint)(delegate* unmanaged<nint, int>)&Drain,
        ["snd_pcm_start"] = (nint)(delegate* unmanaged<nint, int>)&Start,
        ["snd_pcm_resume"] = (nint)(delegate* unmanaged<nint, int>)&Resume,
        ["snd_pcm_close"] = (nint)(delegate* unmanaged<nint, int>)&CloseHandle,
        ["snd_pcm_state"] = (nint)(delegate* unmanaged<nint, int>)&State,
        ["snd_pcm_avail_update"] = (nint)(delegate* unmanaged<nint, long>)&AvailUpdate,
        ["snd_pcm_writei"] = (nint)(delegate* unmanaged<nint, nint, ulong, long>)&WriteReplacement,
        ["snd_pcm_readi"] = (nint)(delegate* unmanaged<nint, nint, ulong, long>)&ReadInterleaved,
        ["snd_pcm_delay"] = (nint)(delegate* unmanaged<nint, long*, int>)&Delay,
        ["snd_pcm_recover"] = (nint)(delegate* unmanaged<nint, int, int, int>)&RecoverReplacement,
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

    // The target, which every replacement is installed for before the engine can call one.
    private static IAlsaRedirectionTarget Target => Volatile.Read(ref redirection)!;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, nint> Redirect(IAlsaRedirectionTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Interlocked.CompareExchange(ref redirection, target, null) is not null)
        {
            throw new InvalidOperationException("Browser ALSA redirection is already installed in this process.");
        }

        return Replacements;
    }

    /// <inheritdoc />
    public nint NewHandle() => (nint)NativeMemory.AllocZeroed(HandleBytes);

    /// <inheritdoc />
    public void FreeHandle(nint handle) => NativeMemory.Free((void*)handle);

    private static nint Original(string name) => Target.Original(name);

    private static int Control(nint pcm, string call) =>
        Target.Control(pcm, call) ?? ((delegate* unmanaged<nint, int>)Original("snd_pcm_" + call))(pcm);

    private static int Guarded2(string name, nint pcm, nint first) =>
        Target.Holds(pcm) ? Target.Refuse(pcm, name) : ((delegate* unmanaged<nint, nint, int>)Original(name))(pcm, first);

    private static int Guarded3(string name, nint pcm, nint first, nint second) =>
        Target.Holds(pcm) ? Target.Refuse(pcm, name) : ((delegate* unmanaged<nint, nint, nint, int>)Original(name))(pcm, first, second);

    private static int Guarded4(string name, nint pcm, nint first, nint second, nint third) =>
        Target.Holds(pcm) ? Target.Refuse(pcm, name) : ((delegate* unmanaged<nint, nint, nint, nint, int>)Original(name))(pcm, first, second, third);

    [UnmanagedCallersOnly]
    private static int Open(nint* pcm, byte* name, int stream, int mode)
    {
        string device = Marshal.PtrToStringUTF8((nint)name) ?? "(null)";
        if (stream != 0)
        {
            int real = ((delegate* unmanaged<nint*, byte*, int, int, int>)Original("snd_pcm_open"))(pcm, name, stream, mode);
            Target.CaptureOpened(device, mode, real, real == 0 ? *pcm : 0);
            return real;
        }

        *pcm = Target.OpenPlayback(device, mode);
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int SetParamsReplacement(nint pcm, int format, int access, uint channels, uint rate, int resample, uint latency) =>
        Target.SetParams(pcm, format, access, channels, rate, resample, latency)
            ?? ((delegate* unmanaged<nint, int, int, uint, uint, int, uint, int>)Original("snd_pcm_set_params"))(pcm, format, access, channels, rate, resample, latency);

    [UnmanagedCallersOnly]
    private static int Prepare(nint pcm) => Control(pcm, "prepare");

    [UnmanagedCallersOnly]
    private static int DropReplacement(nint pcm) => Control(pcm, "drop");

    [UnmanagedCallersOnly]
    private static int Drain(nint pcm) => Control(pcm, "drain");

    [UnmanagedCallersOnly]
    private static int Start(nint pcm) => Control(pcm, "start");

    [UnmanagedCallersOnly]
    private static int Resume(nint pcm) => Control(pcm, "resume");

    [UnmanagedCallersOnly]
    private static int State(nint pcm) => Control(pcm, "state");

    [UnmanagedCallersOnly]
    private static int CloseHandle(nint pcm) => Target.Close(pcm) ?? ((delegate* unmanaged<nint, int>)Original("snd_pcm_close"))(pcm);

    [UnmanagedCallersOnly]
    private static long AvailUpdate(nint pcm) => Target.Available(pcm) ?? ((delegate* unmanaged<nint, long>)Original("snd_pcm_avail_update"))(pcm);

    [UnmanagedCallersOnly]
    private static long WriteReplacement(nint pcm, nint buffer, ulong frames)
    {
        if (Target.FrameBytes(pcm) is not { } frameBytes)
        {
            return ((delegate* unmanaged<nint, nint, ulong, long>)Original("snd_pcm_writei"))(pcm, buffer, frames);
        }

        long offered = (long)Math.Min(frames, (ulong)(int.MaxValue / Math.Max(1, frameBytes)));
        ReadOnlySpan<byte> interleaved = buffer == 0 ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>((void*)buffer, (int)(offered * frameBytes));
        return Target.Write(pcm, interleaved, buffer == 0 ? 0 : offered);
    }

    [UnmanagedCallersOnly]
    private static long ReadInterleaved(nint pcm, nint buffer, ulong frames) =>
        Target.Holds(pcm) ? Target.Refuse(pcm, "snd_pcm_readi") : ((delegate* unmanaged<nint, nint, ulong, long>)Original("snd_pcm_readi"))(pcm, buffer, frames);

    [UnmanagedCallersOnly]
    private static int Delay(nint pcm, long* delay)
    {
        if (Target.Delay(pcm) is not { } frames)
        {
            return ((delegate* unmanaged<nint, long*, int>)Original("snd_pcm_delay"))(pcm, delay);
        }

        *delay = frames;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int RecoverReplacement(nint pcm, int error, int silent) =>
        Target.Recover(pcm, error) ?? ((delegate* unmanaged<nint, int, int, int>)Original("snd_pcm_recover"))(pcm, error, silent);

    [UnmanagedCallersOnly]
    private static byte* Name(nint pcm) =>
        Target.Holds(pcm) ? (byte*)DefaultName.AddrOfPinnedObject() : ((delegate* unmanaged<nint, byte*>)Original("snd_pcm_name"))(pcm);

    [UnmanagedCallersOnly]
    private static int GetParams(nint pcm, ulong* buffer, ulong* period)
    {
        if (!Target.TryGetParams(pcm, out ulong bufferFrames, out ulong periodFrames))
        {
            return ((delegate* unmanaged<nint, ulong*, ulong*, int>)Original("snd_pcm_get_params"))(pcm, buffer, period);
        }

        *buffer = bufferFrames;
        *period = periodFrames;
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
