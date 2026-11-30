// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The redirected PulseAudio playback stream state machine, driven exactly as Chromium drives it: through the replacement
/// functions libcef.so's redirected dlsym hands out, called by pointer. The "real" libpulse functions are test functions
/// remembered through <see cref="LinuxAudioRedirection.Resolve"/>, and Chromium's mainloop API is a test table, so no
/// PulseAudio library or server is involved.
/// </summary>
[Collection(LinuxAudioRedirectionCollection.Name)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Calls the replacements libcef.so receives, with unmanaged PulseAudio structures and callbacks.")]
public sealed unsafe class PulseRedirectionTests : IDisposable
{
    private const uint StartCorked = 0x1;
    private const int FrameRequest = 480;
    private static int nextStream = 0x1000;
    private static int realCalls;
    private static int realUnrefs;
    private static int realConnects;
    private static int stateCallbacks;
    private static int successCallbacks;
    private static int timerRestarts;
    private static int timerFrees;
    private static int rampIndex;
    private static nint timerCallback;
    private static nint timerUserdata;
    private static uint reportedRate;
    private readonly nint _api = (nint)NativeMemory.AllocZeroed(64);
    private readonly MixerCore _core = new();

    /// <summary>Initializes a new instance of the <see cref="PulseRedirectionTests"/> class with fresh fakes.</summary>
    public PulseRedirectionTests()
    {
        realCalls = realUnrefs = realConnects = stateCallbacks = successCallbacks = timerRestarts = timerFrees = rampIndex = 0;
        timerCallback = timerUserdata = 0;
        reportedRate = 0;
        *(nint*)(_api + 40) = (nint)(delegate* unmanaged<nint, PulseTimeValue*, nint, nint, nint>)&TimeNew;
        *(nint*)(_api + 48) = (nint)(delegate* unmanaged<nint, PulseTimeValue*, void>)&TimeRestart;
        *(nint*)(_api + 56) = (nint)(delegate* unmanaged<nint, void>)&TimeFree;
        PulseRedirection.UseMixer(_core);
        Remember("pa_context_new", (nint)(delegate* unmanaged<nint, nint, nint>)&RealContextNew);
        Remember("pa_context_get_server_info", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&RealGetServerInfo);
        Remember("pa_stream_new", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint>)&RealStreamNew);
        Remember("pa_stream_new_with_proplist", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint>)&RealStreamNewWithProplist);
        Remember("pa_stream_set_state_callback", (nint)(delegate* unmanaged<nint, nint, nint, void>)&RealSetCallback);
        Remember("pa_stream_set_write_callback", (nint)(delegate* unmanaged<nint, nint, nint, void>)&RealSetCallback);
        Remember("pa_stream_connect_playback", (nint)(delegate* unmanaged<nint, nint, nint, uint, nint, nint, int>)&RealConnectPlayback);
        Remember("pa_stream_connect_record", (nint)(delegate* unmanaged<nint, nint, nint, uint, int>)&RealConnectRecord);
        Remember("pa_stream_get_state", (nint)(delegate* unmanaged<nint, int>)&RealGetState);
        Remember("pa_stream_get_latency", (nint)(delegate* unmanaged<nint, ulong*, int*, int>)&RealGetLatency);
        Remember("pa_stream_get_device_index", (nint)(delegate* unmanaged<nint, uint>)&RealGetDeviceIndex);
        Remember("pa_stream_disconnect", (nint)(delegate* unmanaged<nint, int>)&RealGetState);
        Remember("pa_stream_unref", (nint)(delegate* unmanaged<nint, void>)&RealUnref);
        Remember("pa_operation_get_state", (nint)(delegate* unmanaged<nint, int>)&RealGetState);
        Remember("pa_operation_unref", (nint)(delegate* unmanaged<nint, void>)&RealUnref);
        Remember("pa_operation_cancel", (nint)(delegate* unmanaged<nint, void>)&RealUnref);
    }

    /// <inheritdoc />
    public void Dispose() => NativeMemory.Free((void*)_api);

    [Fact]
    public void Resolve_HandsOutReplacementsOnlyForRedirectedNamesTheRealLibraryProvides()
    {
        Assert.Equal(0x1234, LinuxAudioRedirection.Resolve("pa_context_connect", 0x1234));
        Assert.Equal(0x1234, LinuxAudioRedirection.Resolve(null, 0x1234));
        Assert.Equal(0, LinuxAudioRedirection.Resolve("pa_stream_new", 0));
        Assert.Equal(PulseRedirection.Replacements["pa_stream_write"], LinuxAudioRedirection.Resolve("pa_stream_write", 0x4321));
        Assert.Equal(0x4321, LinuxAudioRedirection.Real("pa_stream_write"));
        Assert.Throws<InvalidOperationException>(() => LinuxAudioRedirection.Real("pa_never_looked_up"));
    }

    [Fact]
    public void Replacements_CoverChromiumsPlaybackStreamOperationAndServerInfoNames()
    {
        string[] expected =
        [
            "pa_context_new", "pa_context_get_server_info", "pa_stream_new", "pa_stream_new_with_proplist",
            "pa_stream_set_state_callback", "pa_stream_set_write_callback", "pa_stream_connect_playback",
            "pa_stream_connect_record", "pa_stream_get_state", "pa_stream_begin_write", "pa_stream_write", "pa_stream_cork",
            "pa_stream_flush", "pa_stream_get_latency", "pa_stream_get_device_index", "pa_stream_disconnect", "pa_stream_unref",
            "pa_operation_get_state", "pa_operation_unref", "pa_operation_cancel",
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), PulseRedirection.Replacements.Keys.Order(StringComparer.Ordinal));
        Assert.All(PulseRedirection.Replacements.Values, function => Assert.NotEqual(0, function));
    }

    [Fact]
    public void PlaybackStream_IsTakenOverAtConnect_FedByWriteRequestsOnChromiumsMainloop_AndReachesTheMixFromItsFirstSample()
    {
        nint context = NewContext();
        nint stream = NewStream(context, PulsePlaybackStream.Float32, MixerCore.SampleRate, 2, withProplist: true);
        SetCallbacks(stream);
        Assert.Equal(2, realCalls);

        Assert.Equal(0, Connect(stream, "denice_explicit", StartCorked));

        Assert.Equal(1, PulseRedirection.OpenStreams);
        Assert.Equal(1, _core.RegisteredSources);
        Assert.Equal(0, realConnects);
        Assert.Equal(1, stateCallbacks);
        Assert.Equal(2, Call<int>("pa_stream_get_state", stream));
        Assert.Equal(uint.MaxValue, ((delegate* unmanaged<nint, uint>)Replacement("pa_stream_get_device_index"))(stream));
        Assert.NotEqual(0, timerCallback);

        // Corked: a write request asks Chromium for nothing and the mix takes nothing.
        FireTimer();
        Assert.Equal(0, rampIndex);
        Assert.Equal(1, timerRestarts);

        nint operation = ((delegate* unmanaged<nint, int, nint, nint, nint>)Replacement("pa_stream_cork"))(stream, 0, (nint)(delegate* unmanaged<nint, int, nint, void>)&Succeeded, 0);
        Assert.Equal(1, successCallbacks);
        Assert.Equal(1, Call<int>("pa_operation_get_state", operation));
        ((delegate* unmanaged<nint, void>)Replacement("pa_operation_cancel"))(operation);
        ((delegate* unmanaged<nint, void>)Replacement("pa_operation_unref"))(operation);
        Assert.Equal(0, realUnrefs);

        // Uncorked: requests are delivered until the stream holds twice its prebuffer (four 480-frame requests).
        FireTimer();
        Assert.Equal(4 * FrameRequest, rampIndex);
        Assert.Equal(((4 * FrameRequest) + 240) * 1_000_000UL / MixerCore.SampleRate, Latency(stream));

        float[] left = new float[240];
        float[] right = new float[240];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0f, left[0]);
        Assert.Equal(Ramp(100), left[100]);
        Assert.Equal(-Ramp(239), right[239]);

        _ = ((delegate* unmanaged<nint, nint, nint, nint>)Replacement("pa_stream_flush"))(stream, 0, 0);
        Assert.Equal(240 * 1_000_000UL / MixerCore.SampleRate, Latency(stream));

        Assert.Equal(0, Call<int>("pa_stream_disconnect", stream));
        Assert.Equal(1, timerFrees);
        Assert.Equal(0, _core.RegisteredSources);
        Assert.Equal(4, Call<int>("pa_stream_get_state", stream));

        ((delegate* unmanaged<nint, void>)Replacement("pa_stream_unref"))(stream);
        Assert.Equal(0, PulseRedirection.OpenStreams);
        Assert.Equal(1, realUnrefs);
        Assert.Null(_core.Failure);
    }

    [Fact]
    public void PlaybackStream_At44100HzSigned16Mono_IsConvertedToTheMixerRateAndBothChannels()
    {
        nint context = NewContext();
        nint stream = NewStream(context, PulsePlaybackStream.Signed16, 44_100, 1, withProplist: false);
        uint* attributes = stackalloc uint[5] { uint.MaxValue, 8820, uint.MaxValue, 1764, uint.MaxValue };
        Assert.Equal(0, ((delegate* unmanaged<nint, nint, nint, uint, nint, nint, int>)Replacement("pa_stream_connect_playback"))(stream, 0, (nint)attributes, 0, 0, 0));

        // Four of Chromium's 882-frame (20 ms) requests: more than the stream's 1920-frame prebuffer at the mixer rate.
        for (int request = 0; request < 4; request++)
        {
            nint data;
            nuint bytes = nuint.MaxValue;
            Assert.Equal(0, ((delegate* unmanaged<nint, nint*, nuint*, int>)Replacement("pa_stream_begin_write"))(stream, &data, &bytes));
            Assert.Equal(1764u, (uint)bytes);
            new Span<short>((void*)data, 882).Fill(16384);
            Assert.Equal(0, ((delegate* unmanaged<nint, nint, nuint, nint, long, int, int>)Replacement("pa_stream_write"))(stream, data, bytes, 0, 0, 0));
        }

        long pending = ((long)Latency(stream) * MixerCore.SampleRate / 1_000_000) - 240;
        Assert.InRange(pending, 3830, 3845);
        float[] left = new float[256];
        float[] right = new float[256];
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0.5f, left[100], 3);
        Assert.Equal(left[100], right[100]);
        ((delegate* unmanaged<nint, void>)Replacement("pa_stream_unref"))(stream);
        Assert.Equal(0, _core.RegisteredSources);
    }

    [Fact]
    public void PlaybackStream_WithAFormatDeniceDoesNotConvert_IsReportedAsAMixerFailure()
    {
        nint stream = NewStream(NewContext(), 7, MixerCore.SampleRate, 2, withProplist: false);

        Assert.Equal(0, Connect(stream, null, 0));

        Assert.Contains("sample format 7", _core.Failure, StringComparison.Ordinal);
        ((delegate* unmanaged<nint, void>)Replacement("pa_stream_unref"))(stream);
    }

    [Fact]
    public void PlaybackStream_WithAnUnknownMainloop_CannotRequestDataAndIsReported()
    {
        nint stream = NewStream(0x7777, PulsePlaybackStream.Float32, MixerCore.SampleRate, 2, withProplist: false);

        Assert.Equal(0, Connect(stream, null, 0));

        Assert.Contains("mainloop API is unknown", _core.Failure, StringComparison.Ordinal);
        Assert.Equal(0, Call<int>("pa_stream_disconnect", stream));
        Assert.Equal(0, timerFrees);
        ((delegate* unmanaged<nint, void>)Replacement("pa_stream_unref"))(stream);
    }

    [Fact]
    public void RecordStreamsAndUnknownStreams_StayWithTheRealLibrary()
    {
        nint context = NewContext();
        nint record = NewStream(context, PulsePlaybackStream.Float32, MixerCore.SampleRate, 1, withProplist: false);
        Assert.Equal(0, ((delegate* unmanaged<nint, nint, nint, uint, int>)Replacement("pa_stream_connect_record"))(record, 0, 0, 0));
        Assert.Equal(99, Call<int>("pa_stream_get_state", record));
        Assert.Equal(7UL, Latency(record));
        Assert.Equal(5u, ((delegate* unmanaged<nint, uint>)Replacement("pa_stream_get_device_index"))(record));
        Assert.Equal(99, Call<int>("pa_stream_disconnect", record));

        // A stream DENICE never saw created is connected by the real library.
        Assert.Equal(0, Connect(0x5555, null, 0));
        Assert.Equal(1, realConnects);
        Assert.Equal(99, Call<int>("pa_operation_get_state", 0x6666));
        ((delegate* unmanaged<nint, void>)Replacement("pa_operation_unref"))(0x6666);
        ((delegate* unmanaged<nint, void>)Replacement("pa_stream_unref"))(record);
        Assert.Equal(2, realUnrefs);
        Assert.Equal(0, PulseRedirection.OpenStreams);
    }

    [Fact]
    public void ServerInfo_ReportsTheMixerRateToChromium()
    {
        nint context = NewContext();

        nint operation = ((delegate* unmanaged<nint, nint, nint, nint>)Replacement("pa_context_get_server_info"))(context, (nint)(delegate* unmanaged<nint, nint, nint, void>)&ServerInfo, 0);

        Assert.Equal(0x9000, operation);
        Assert.Equal((uint)MixerCore.SampleRate, reportedRate);
    }

    [Fact]
    public void PulseTimeValue_AddsMicrosecondsAcrossTheSecondBoundary()
    {
        var time = new PulseTimeValue { Seconds = 10, Microseconds = 999_000 };

        PulseTimeValue later = time.Add(2500);

        Assert.Equal(11, later.Seconds);
        Assert.Equal(1500, later.Microseconds);
        Assert.InRange(PulseAudio.Shared.Now(0).Seconds, 1_700_000_000, long.MaxValue);
    }

    [Fact]
    public void TheNativeEnvironmentTakesAVariableAndRefusesAnInvalidName()
    {
        PulseAudio.Shared.SetEnvironment("DENICE_NATIVE_ENVIRONMENT_TEST", "set");

        Assert.Throws<InvalidOperationException>(() => PulseAudio.Shared.SetEnvironment("DENICE=INVALID", "set"));
        Assert.Throws<ArgumentException>(() => PulseAudio.Shared.SetEnvironment(string.Empty, "set"));
    }

    private static float Ramp(int index) => index * 1e-4f;

    private static void Remember(string name, nint real) => Assert.Equal(PulseRedirection.Replacements[name], LinuxAudioRedirection.Resolve(name, real));

    private static nint Replacement(string name) => PulseRedirection.Replacements[name];

    private static T Call<T>(string name, nint argument)
        where T : unmanaged => ((delegate* unmanaged<nint, T>)Replacement(name))(argument);

    private static ulong Latency(nint stream)
    {
        ulong microseconds;
        int* negative = stackalloc int[1];
        negative[0] = -1;
        Assert.Equal(0, ((delegate* unmanaged<nint, ulong*, int*, int>)Replacement("pa_stream_get_latency"))(stream, &microseconds, negative));

        // DENICE's own streams report a positive latency; the real library's (a test function here) reports 7, negative.
        Assert.Equal(microseconds == 7 ? 1 : 0, negative[0]);
        return microseconds;
    }

    private static int Connect(nint stream, string? device, uint flags)
    {
        byte[] name = System.Text.Encoding.UTF8.GetBytes((device ?? string.Empty) + "\0");
        fixed (byte* text = name)
        {
            return ((delegate* unmanaged<nint, nint, nint, uint, nint, nint, int>)Replacement("pa_stream_connect_playback"))(stream, device is null ? 0 : (nint)text, 0, flags, 0, 0);
        }
    }

    private static void SetCallbacks(nint stream)
    {
        ((delegate* unmanaged<nint, nint, nint, void>)Replacement("pa_stream_set_state_callback"))(stream, (nint)(delegate* unmanaged<nint, nint, void>)&StateChanged, 0);
        ((delegate* unmanaged<nint, nint, nint, void>)Replacement("pa_stream_set_write_callback"))(stream, (nint)(delegate* unmanaged<nint, nuint, nint, void>)&WriteRequested, 0);
    }

    [UnmanagedCallersOnly]
    private static nint TimeNew(nint api, PulseTimeValue* due, nint callback, nint userdata)
    {
        timerCallback = callback;
        timerUserdata = userdata;
        return 0xE000;
    }

    [UnmanagedCallersOnly]
    private static void TimeRestart(nint timeEvent, PulseTimeValue* due) => timerRestarts++;

    [UnmanagedCallersOnly]
    private static void TimeFree(nint timeEvent) => timerFrees++;

    [UnmanagedCallersOnly]
    private static nint RealContextNew(nint api, nint name) => 0x7000;

    [UnmanagedCallersOnly]
    private static nint RealGetServerInfo(nint context, nint callback, nint userdata)
    {
        // pa_server_info: four strings, then pa_sample_spec { format, rate, channels } at 32, ..., the default sink name at 48.
        byte* info = stackalloc byte[200];
        new Span<byte>(info, 200).Clear();
        *(uint*)(info + 36) = 44_100;
        info[40] = 2;
        ((delegate* unmanaged<nint, nint, nint, void>)callback)(context, (nint)info, userdata);
        return 0x9000;
    }

    [UnmanagedCallersOnly]
    private static void ServerInfo(nint context, nint info, nint userdata)
    {
        if (info != 0)
        {
            reportedRate = *(uint*)(info + 36);
        }
    }

    [UnmanagedCallersOnly]
    private static nint RealStreamNew(nint context, nint name, nint spec, nint map) => nextStream++;

    [UnmanagedCallersOnly]
    private static nint RealStreamNewWithProplist(nint context, nint name, nint spec, nint map, nint properties) => nextStream++;

    [UnmanagedCallersOnly]
    private static void RealSetCallback(nint stream, nint callback, nint userdata) => realCalls++;

    [UnmanagedCallersOnly]
    private static int RealConnectPlayback(nint stream, nint device, nint attributes, uint flags, nint volume, nint sync)
    {
        realConnects++;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int RealConnectRecord(nint stream, nint device, nint attributes, uint flags) => 0;

    [UnmanagedCallersOnly]
    private static int RealGetState(nint handle) => 99;

    [UnmanagedCallersOnly]
    private static int RealGetLatency(nint stream, ulong* microseconds, int* negative)
    {
        *microseconds = 7;
        *negative = 1;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static uint RealGetDeviceIndex(nint stream) => 5;

    [UnmanagedCallersOnly]
    private static void RealUnref(nint handle) => realUnrefs++;

    [UnmanagedCallersOnly]
    private static void StateChanged(nint stream, nint userdata) => stateCallbacks++;

    [UnmanagedCallersOnly]
    private static void Succeeded(nint stream, int success, nint userdata) => successCallbacks++;

    [UnmanagedCallersOnly]
    private static void WriteRequested(nint stream, nuint bytes, nint userdata)
    {
        nint data;
        nuint size = bytes;
        _ = ((delegate* unmanaged<nint, nint*, nuint*, int>)Replacement("pa_stream_begin_write"))(stream, &data, &size);
        int frames = (int)size / 8;
        var samples = (float*)data;
        for (int frame = 0; frame < frames; frame++)
        {
            samples[2 * frame] = Ramp(rampIndex);
            samples[(2 * frame) + 1] = -Ramp(rampIndex);
            rampIndex++;
        }

        _ = ((delegate* unmanaged<nint, nint, nuint, nint, long, int, int>)Replacement("pa_stream_write"))(stream, data, size, 0, 0, 0);
    }

    private static nint NewStream(nint context, int format, int rate, byte channels, bool withProplist)
    {
        byte* spec = stackalloc byte[12];
        *(int*)spec = format;
        *(int*)(spec + 4) = rate;
        spec[8] = channels;
        byte* name = stackalloc byte[] { (byte)'s', 0 };
        return withProplist
            ? ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)Replacement("pa_stream_new_with_proplist"))(context, (nint)name, (nint)spec, 0, 0)
            : ((delegate* unmanaged<nint, nint, nint, nint, nint>)Replacement("pa_stream_new"))(context, (nint)name, (nint)spec, 0);
    }

    private void FireTimer() => ((delegate* unmanaged<nint, nint, PulseTimeValue*, nint, void>)timerCallback)(_api, 0xE000, null, timerUserdata);

    private nint NewContext()
    {
        byte* name = stackalloc byte[] { (byte)'c', 0 };
        return ((delegate* unmanaged<nint, nint, nint>)Replacement("pa_context_new"))(_api, (nint)name);
    }
}
