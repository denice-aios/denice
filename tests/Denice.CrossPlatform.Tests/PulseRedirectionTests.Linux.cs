// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The redirected PulseAudio playback stream state machine, driven through what answers the replacement functions
/// libcef.so's redirected dlsym hands out, in the order Chromium calls them. The PulseAudio owner's replacements only
/// translate arguments; here a fake owner side records every call through Chromium's callbacks and its mainloop's time
/// events, so no PulseAudio library or server is involved. Each test installs the redirection on its own test layer, over a
/// real loaded image whose slots are never written (<see cref="ImagePatcherProbe"/>).
/// </summary>
public sealed class PulseRedirectionTests
{
    private const uint StartCorked = 0x1;
    private const int FrameRequest = 480;
    private const nint Api = 0xA000;
    private const nint Context = 0x7000;
    private static readonly PulseCallback StateCallback = new(0x51, 0);
    private static readonly PulseCallback WriteCallback = new(0x52, 0);
    private readonly MixerCore _core = new();
    private readonly FakePulseHost _host = new();
    private readonly PulseRedirection _redirection = new();
    private ImagePatcherProbe? _patcher;
    private nint _nextStream = 0x1000;
    private int _rampIndex;

    /// <summary>Initializes a new instance of the <see cref="PulseRedirectionTests"/> class with fresh fakes.</summary>
    public PulseRedirectionTests() =>
        _host.Requested = (stream, bytes) => Assert.Equal(0, _redirection.Write(stream, Ramp(bytes / 8), 0, 0));

    [Fact]
    public void Resolve_HandsOutReplacementsOnlyForRedirectedNamesTheRealLibraryProvides()
    {
        using TestLayer t = Install();
        Assert.Equal(0x1234, _redirection.Resolve("pa_context_connect", 0x1234));
        Assert.Equal(0x1234, _redirection.Resolve(null, 0x1234));
        Assert.Equal(0, _redirection.Resolve("pa_stream_new", 0));
        Assert.Equal(_host.Replacements["pa_stream_write"], _redirection.Resolve("pa_stream_write", 0x4321));
        Assert.Equal(0x4321, _redirection.Real("pa_stream_write"));
        Assert.Throws<InvalidOperationException>(() => _redirection.Real("pa_never_looked_up"));
        Assert.Same(_redirection, _host.Installed);
        Assert.Same(_redirection, _patcher!.LookupTarget);
    }

    [Fact]
    public void PlaybackStream_IsTakenOverAtConnect_FedByWriteRequestsOnChromiumsMainloop_AndReachesTheMixFromItsFirstSample()
    {
        using TestLayer t = Install();
        nint stream = NewStream(Context, PulsePlaybackStream.Float32, MixerCore.SampleRate, 2);
        Assert.False(_redirection.TakeCallback(stream, StateCallback, write: false));
        Assert.False(_redirection.TakeCallback(stream, WriteCallback, write: true));

        Assert.Equal(0, _redirection.ConnectPlayback(stream, "denice_explicit", null, StartCorked));

        Assert.Equal(1, _redirection.OpenStreams);
        Assert.Equal(1, _core.RegisteredSources);
        Assert.Equal([stream], _host.Cleared);
        Assert.Equal([StateCallback], _host.Notified);
        Assert.True(_redirection.Holds(stream));
        Assert.Equal(2, _redirection.State(stream));
        Assert.Equal(uint.MaxValue, _redirection.DeviceIndex(stream));
        Assert.Equal(FrameRequest * 8, _redirection.RequestBytes(stream));
        TimerEvent timer = Assert.Single(_host.Timers);
        nint userdata = timer.Userdata;
        Assert.Equal(Api, timer.MainloopApi);

        // Corked: a write request asks Chromium for nothing and the mix takes nothing.
        Assert.Equal(2500UL, _redirection.TimerFired(FakePulseHost.TimeEvent, userdata));
        Assert.Equal(0, _rampIndex);

        _redirection.Cork(stream, corked: false);

        // Uncorked: requests are delivered until the stream holds twice its prebuffer (four 480-frame requests).
        Assert.Equal(2500UL, _redirection.TimerFired(FakePulseHost.TimeEvent, userdata));
        Assert.Equal(4 * FrameRequest, _rampIndex);
        Assert.Equal(((4 * FrameRequest) + 240) * 1_000_000UL / MixerCore.SampleRate, _redirection.LatencyMicroseconds(stream));

        float[] left = new float[240];
        float[] right = new float[240];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0f, left[0]);
        Assert.Equal(RampSample(100), left[100]);
        Assert.Equal(-RampSample(239), right[239]);

        _redirection.Flush(stream);
        Assert.Equal(240 * 1_000_000UL / MixerCore.SampleRate, _redirection.LatencyMicroseconds(stream));

        _redirection.Disconnect(stream);
        Assert.Equal(1, _host.TimersFreed);
        Assert.Equal(0, _core.RegisteredSources);
        Assert.Equal(4, _redirection.State(stream));

        _redirection.Release(stream);
        Assert.Equal(0, _redirection.OpenStreams);
        Assert.False(_redirection.Holds(stream));
        Assert.Null(_core.Failure);
    }

    [Fact]
    public void PlaybackStream_At44100HzSigned16Mono_IsConvertedToTheMixerRateAndBothChannels()
    {
        using TestLayer t = Install();
        nint stream = NewStream(Context, PulsePlaybackStream.Signed16, 44_100, 1);
        var attributes = new PulseBufferAttributes { MaximumLength = uint.MaxValue, TargetLength = 8820, Prebuffer = uint.MaxValue, MinimumRequest = 1764, FragmentSize = uint.MaxValue };
        Assert.Equal(0, _redirection.ConnectPlayback(stream, null, attributes, 0));
        Assert.Equal(1764, _redirection.RequestBytes(stream));

        // Four of Chromium's 882-frame (20 ms) requests: more than the stream's 1920-frame prebuffer at the mixer rate.
        short[] request = new short[882];
        Array.Fill(request, (short)16384);
        for (int round = 0; round < 4; round++)
        {
            Assert.Equal(0, _redirection.Write(stream, MemoryMarshal.AsBytes(request.AsSpan()), 0, 0));
        }

        long pending = ((long)_redirection.LatencyMicroseconds(stream) * MixerCore.SampleRate / 1_000_000) - 240;
        Assert.InRange(pending, 3830, 3845);
        float[] left = new float[256];
        float[] right = new float[256];
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0.5f, left[100], 3);
        Assert.Equal(left[100], right[100]);
        _redirection.Release(stream);
        Assert.Equal(0, _core.RegisteredSources);
    }

    [Fact]
    public void PlaybackStream_WithAFormatDeniceDoesNotConvert_IsReportedAsAMixerFailure()
    {
        using TestLayer t = Install();
        nint stream = NewStream(Context, 7, MixerCore.SampleRate, 2);

        Assert.Equal(0, _redirection.ConnectPlayback(stream, null, null, 0));

        Assert.Contains("sample format 7", _core.Failure, StringComparison.Ordinal);
        _redirection.Release(stream);
    }

    [Fact]
    public void PlaybackStream_WithAnUnknownMainloop_CannotRequestDataAndIsReported()
    {
        using TestLayer t = Install();
        nint stream = NewStream(0x7777, PulsePlaybackStream.Float32, MixerCore.SampleRate, 2);

        Assert.Equal(0, _redirection.ConnectPlayback(stream, null, null, 0));

        Assert.Contains("mainloop API is unknown", _core.Failure, StringComparison.Ordinal);
        Assert.Empty(_host.Timers);
        _redirection.Disconnect(stream);
        Assert.Equal(0, _host.TimersFreed);
        _redirection.Release(stream);
    }

    [Fact]
    public void RecordStreamsAndUnknownStreams_StayWithTheRealLibrary()
    {
        using TestLayer t = Install();
        nint record = NewStream(Context, PulsePlaybackStream.Float32, MixerCore.SampleRate, 1);
        _redirection.RecordConnecting(record, null);
        Assert.False(_redirection.Holds(record));

        // A callback on a stream that is no longer pending, or was never seen, still reaches the real stream.
        Assert.False(_redirection.TakeCallback(record, StateCallback, write: false));

        // A stream DENICE never saw created, or a record stream, is connected by the real library.
        Assert.Null(_redirection.ConnectPlayback(0x5555, null, null, 0));
        Assert.Null(_redirection.ConnectPlayback(record, null, null, 0));
        _redirection.Release(record);
        Assert.Equal(0, _redirection.OpenStreams);
        Assert.Empty(_host.Cleared);
    }

    [Fact]
    public void ServerInfo_ReportsTheMixerRateToChromium()
    {
        using TestLayer t = Install();
        _redirection.ServerInfoRequested();

        Assert.Equal((uint)MixerCore.SampleRate, _redirection.ServerInfoArrived(44_100, 2, "sink"));
    }

    [Fact]
    public void PulseTimeValue_AddsMicrosecondsAcrossTheSecondBoundary()
    {
        using TestLayer t = Install();
        var time = new PulseTimeValue { Seconds = 10, Microseconds = 999_000 };

        PulseTimeValue later = time.Add(2500);

        Assert.Equal(11, later.Seconds);
        Assert.Equal(1500, later.Microseconds);
        Assert.InRange(ServiceLookup.Get<IPulseAudio>().Now(0).Seconds, 1_700_000_000, long.MaxValue);
    }

    [Fact]
    public void TheNativeEnvironmentTakesAVariableAndRefusesAnInvalidName()
    {
        using TestLayer t = Install();
        ServiceLookup.Get<IPulseAudio>().SetEnvironment("DENICE_NATIVE_ENVIRONMENT_TEST", "set");

        Assert.Throws<InvalidOperationException>(() => ServiceLookup.Get<IPulseAudio>().SetEnvironment("DENICE=INVALID", "set"));
        Assert.Throws<ArgumentException>(() => ServiceLookup.Get<IPulseAudio>().SetEnvironment(string.Empty, "set"));
    }

    private static float RampSample(int index) => index * 1e-4f;

    // The test's layer: the fake owner side and mixer core, and the real image patcher wrapped so nothing is patched; then
    // the redirection is installed over this process's libSystem.Native.so, libcef.so's lookups are resolved for every
    // redirected name, and Chromium's context is created.
    private TestLayer Install()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.Use<IPulseRedirectionHost>(_host);
        t.Use(_core);
        t.Wrap<IImagePatcher>(real => _patcher = new ImagePatcherProbe(real));
        _redirection.Install(ElfJumpSlots.Find("/libSystem.Native.so"));
        foreach (string name in FakePulseHost.Names)
        {
            Assert.Equal(_host.Replacements[name], _redirection.Resolve(name, 0x9000));
        }

        _redirection.ContextCreated(Context, Api, "c");
        return t;
    }

    private nint NewStream(nint context, int format, int rate, byte channels)
    {
        nint stream = _nextStream++;
        _redirection.StreamCreated(stream, context, "s", new PulseSampleSpec { Format = format, Rate = (uint)rate, Channels = channels });
        return stream;
    }

    // Chromium's answer to a write request: the next ramp samples, interleaved stereo float, the right channel negated.
    private byte[] Ramp(int frames)
    {
        float[] samples = new float[2 * frames];
        for (int frame = 0; frame < frames; frame++)
        {
            samples[2 * frame] = RampSample(_rampIndex);
            samples[(2 * frame) + 1] = -RampSample(_rampIndex);
            _rampIndex++;
        }

        return MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
    }

    /// <summary>A time event created on a mainloop API.</summary>
    /// <param name="MainloopApi">The mainloop API.</param>
    /// <param name="Userdata">The userdata its firings carry.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TimerEvent(nint MainloopApi, nint Userdata);

    /// <summary>The PulseAudio owner's redirection side: records each call through Chromium's functions.</summary>
    private sealed class FakePulseHost : IPulseRedirectionHost
    {
        internal const nint TimeEvent = 0xE000;

        internal static readonly string[] Names =
        [
            "pa_context_new", "pa_context_get_server_info", "pa_stream_new", "pa_stream_new_with_proplist",
            "pa_stream_set_state_callback", "pa_stream_set_write_callback", "pa_stream_connect_playback",
            "pa_stream_connect_record", "pa_stream_get_state", "pa_stream_begin_write", "pa_stream_write", "pa_stream_cork",
            "pa_stream_flush", "pa_stream_get_latency", "pa_stream_get_device_index", "pa_stream_disconnect", "pa_stream_unref",
            "pa_operation_get_state", "pa_operation_unref", "pa_operation_cancel",
        ];

        internal Dictionary<string, nint> Replacements { get; } =
            Names.Select((name, index) => (name, index)).ToDictionary(pair => pair.name, pair => (nint)(0x100 + pair.index), StringComparer.Ordinal);

        internal IPulseRedirectionTarget? Installed { get; private set; }

        internal Action<nint, int> Requested { get; set; } = (_, _) => { };

        internal List<nint> Cleared { get; } = [];

        internal List<PulseCallback> Notified { get; } = [];

        internal List<TimerEvent> Timers { get; } = [];

        internal int TimersFreed { get; private set; }

        public IReadOnlyDictionary<string, nint> Redirect(IPulseRedirectionTarget target)
        {
            Installed = target;
            return Replacements;
        }

        public void ClearRealCallbacks(nint stream, nint setStateCallback, nint setWriteCallback)
        {
            Assert.Equal(0x9000, setStateCallback);
            Assert.Equal(0x9000, setWriteCallback);
            Cleared.Add(stream);
        }

        public void Notify(PulseCallback callback, nint stream) => Notified.Add(callback);

        public void Request(PulseCallback callback, nint stream, int bytes)
        {
            Assert.Equal(WriteCallback, callback);
            Requested(stream, bytes);
        }

        public nint NewTimer(nint api, nint userdata)
        {
            Timers.Add(new TimerEvent(api, userdata));
            return TimeEvent;
        }

        public void FreeTimer(nint api, nint timeEvent) => TimersFreed++;
    }
}
