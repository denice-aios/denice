// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The redirected PulseAudio playback stream state machine, driven through the redirection's bookkeeping
/// (<see cref="PulseEngineRedirection"/>) that the replacement functions libcef.so's redirected dlsym hands out ask, in the
/// order Chromium calls them, with the Linux library's <see cref="PulseRedirection"/> answering. The PulseAudio owner's
/// replacements only translate arguments; here a fake records every call through Chromium's callbacks and its mainloop's
/// time events, so no PulseAudio library or server is involved. The install itself patches a real loaded image whose slots
/// are never written (<see cref="ImagePatcherProbe"/>).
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
    private readonly FakeEngineCalls _host = new();
    private readonly PulseRedirection _redirection = new();
    private readonly PulseEngineRedirection _engine;
    private nint _nextStream = 0x1000;
    private int _rampIndex;

    /// <summary>Initializes a new instance of the <see cref="PulseRedirectionTests"/> class with fresh fakes.</summary>
    public PulseRedirectionTests()
    {
        _engine = new PulseEngineRedirection("/libcef.so", FakeEngineCalls.Replacements, _redirection, PulseRedirection.Pacing);
        _host.Requested = (stream, bytes) => Assert.Equal(0, _redirection.Write(Stream(stream), Ramp(bytes / 8), 0, 0));
    }

    [Fact]
    public void Release_RecordsAFailureLeavingTheMixer_AndNeverThrowsIntoChromium()
    {
        // Released without a disconnect, the stream leaves the mixer in its own Dispose; that leave fails here.
        using TestLayer t = Install();
        t.Wrap<IMixer>(real => new LeaveFailingMixer(real));
        nint stream = NewStream(Context, PulsePlaybackStream.Float32, MixerCore.SampleRate, 2);
        Assert.Equal(0, _engine.ConnectPlayback(stream, "denice_explicit", null, StartCorked));
        Assert.Equal(1, _core.RegisteredSources);

        _engine.Release(stream);

        Assert.Equal(0, _redirection.OpenStreams);
        Assert.Null(_engine.Taken(stream));
        Assert.Contains(LeaveFailingMixer.Failure, _core.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_HandsOutReplacementsOnlyForRedirectedNamesTheRealLibraryProvides()
    {
        using TestLayer t = Install();
        Assert.Equal(0x1234, _engine.Resolve("pa_context_connect", 0x1234));
        Assert.Equal(0x1234, _engine.Resolve(null, 0x1234));
        Assert.Equal(0, _engine.Resolve("pa_stream_new", 0));
        Assert.Equal(FakeEngineCalls.Replacements["pa_stream_write"], _engine.Resolve("pa_stream_write", 0x4321));
        Assert.Equal(0x4321, _engine.Real("pa_stream_write"));
        Assert.Throws<InvalidOperationException>(() => _engine.Real("pa_never_looked_up"));
        Assert.Same(_redirection, _engine.Target);
    }

    [Fact]
    public void Install_HandsTheImagesDlsymToTheRedirectionAndTheImageToTheAlsaOwner()
    {
        using TestLayer t = Install();
        ImagePatcherProbe? patcher = null;
        var alsa = new FakeAlsaOwner();
        t.Wrap<IImagePatcher>(real => patcher = new ImagePatcherProbe(real));
        t.Use<IAlsaRedirectionHost>(alsa);
        var target = new AlsaRedirection();

        PatchedImage image = PulseAudio.Patch(ElfJumpSlots.Find("/libSystem.Native.so"), _engine, target);

        Assert.Same(_engine, patcher!.LookupTarget);
        Assert.Same(target, alsa.Target);
        Assert.EndsWith("/libSystem.Native.so", alsa.Image!.Path, StringComparison.Ordinal);
        Assert.Equal(alsa.Image.Path, image.Path);
        Assert.Equal(image.JumpSlotCount, image.ImportNames.Count);
        Assert.StartsWith("load bias 0x", image.Layout, StringComparison.Ordinal);
        Assert.Empty(image.PatchNotes);
        Assert.Empty(patcher.ReplacedSlots);
    }

    [Fact]
    public void PlaybackStream_IsTakenOverAtConnect_FedByWriteRequestsOnChromiumsMainloop_AndReachesTheMixFromItsFirstSample()
    {
        using TestLayer t = Install();
        nint stream = NewStream(Context, PulsePlaybackStream.Float32, MixerCore.SampleRate, 2);
        Assert.False(_engine.TakeCallback(stream, StateCallback, write: false));
        Assert.False(_engine.TakeCallback(stream, WriteCallback, write: true));

        Assert.Equal(0, _engine.ConnectPlayback(stream, "denice_explicit", null, StartCorked));

        Assert.Equal(1, _redirection.OpenStreams);
        Assert.Equal(1, _core.RegisteredSources);
        Assert.Equal([stream], _host.Cleared);
        Assert.Equal([StateCallback], _host.Notified);
        Assert.Equal(Stream(stream), _engine.Taken(stream));
        Assert.True(_engine.TakeCallback(stream, WriteCallback, write: true), "a taken stream keeps Chromium's callbacks");
        Assert.Equal(2, _redirection.State(Stream(stream)));
        Assert.Equal(uint.MaxValue, _redirection.DeviceIndex(Stream(stream)));
        Assert.Equal(FrameRequest * 8, _redirection.RequestBytes(Stream(stream)));
        TimerEvent timer = Assert.Single(_host.Timers);
        nint userdata = timer.Userdata;
        Assert.Equal(Api, timer.MainloopApi);

        // Corked: a write request asks Chromium for nothing and the mix takes nothing.
        Assert.Equal(2500UL, _engine.TimerFired(FakeEngineCalls.TimeEvent, userdata));
        Assert.Equal(0, _rampIndex);
        Assert.Equal(0UL, _engine.TimerFired(FakeEngineCalls.TimeEvent + 1, userdata));

        _redirection.Cork(Stream(stream), corked: false);

        // Uncorked: requests are delivered until the stream holds twice its prebuffer (four 480-frame requests).
        Assert.Equal(2500UL, _engine.TimerFired(FakeEngineCalls.TimeEvent, userdata));
        Assert.Equal(4 * FrameRequest, _rampIndex);
        Assert.Equal(((4 * FrameRequest) + 240) * 1_000_000UL / MixerCore.SampleRate, _redirection.LatencyMicroseconds(Stream(stream)));

        float[] left = new float[240];
        float[] right = new float[240];
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0f, left[0]);
        Assert.Equal(RampSample(100), left[100]);
        Assert.Equal(-RampSample(239), right[239]);

        _redirection.Flush(Stream(stream));
        Assert.Equal(240 * 1_000_000UL / MixerCore.SampleRate, _redirection.LatencyMicroseconds(Stream(stream)));

        Assert.True(_engine.Disconnect(stream));
        Assert.Equal(1, _host.TimersFreed);
        Assert.Equal(0, _core.RegisteredSources);
        Assert.Equal(4, _redirection.State(Stream(stream)));

        _engine.Release(stream);
        Assert.Equal(0, _redirection.OpenStreams);
        Assert.Null(_engine.Taken(stream));
        Assert.Null(_core.Failure);
    }

    [Fact]
    public void PlaybackStream_At44100HzSigned16Mono_IsConvertedToTheMixerRateAndBothChannels()
    {
        using TestLayer t = Install();
        nint stream = NewStream(Context, PulsePlaybackStream.Signed16, 44_100, 1);
        var attributes = new PulseBufferAttributes { MaximumLength = uint.MaxValue, TargetLength = 8820, Prebuffer = uint.MaxValue, MinimumRequest = 1764, FragmentSize = uint.MaxValue };
        Assert.Equal(0, _engine.ConnectPlayback(stream, null, attributes, 0));
        Assert.Equal(1764, _redirection.RequestBytes(Stream(stream)));

        // Four of Chromium's 882-frame (20 ms) requests: more than the stream's 1920-frame prebuffer at the mixer rate.
        short[] request = new short[882];
        Array.Fill(request, (short)16384);
        for (int round = 0; round < 4; round++)
        {
            Assert.Equal(0, _redirection.Write(Stream(stream), MemoryMarshal.AsBytes(request.AsSpan()), 0, 0));
        }

        long pending = ((long)_redirection.LatencyMicroseconds(Stream(stream)) * MixerCore.SampleRate / 1_000_000) - 240;
        Assert.InRange(pending, 3830, 3845);
        float[] left = new float[256];
        float[] right = new float[256];
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        _core.RenderCycle(left, right, 0);
        Assert.Equal(0.5f, left[100], 3);
        Assert.Equal(left[100], right[100]);
        _engine.Release(stream);
        Assert.Equal(0, _core.RegisteredSources);
    }

    [Fact]
    public void PlaybackStream_WithAFormatDeniceDoesNotConvert_IsReportedAsAMixerFailure()
    {
        using TestLayer t = Install();
        nint stream = NewStream(Context, 7, MixerCore.SampleRate, 2);

        Assert.Equal(0, _engine.ConnectPlayback(stream, null, null, 0));

        Assert.Contains("sample format 7", _core.Failure, StringComparison.Ordinal);
        _engine.Release(stream);
    }

    [Fact]
    public void PlaybackStream_WithAnUnknownMainloop_CannotRequestDataAndIsReported()
    {
        using TestLayer t = Install();
        nint stream = NewStream(0x7777, PulsePlaybackStream.Float32, MixerCore.SampleRate, 2);

        Assert.Equal(0, _engine.ConnectPlayback(stream, null, null, 0));

        Assert.Contains("mainloop API is unknown", _core.Failure, StringComparison.Ordinal);
        Assert.Empty(_host.Timers);
        Assert.True(_engine.Disconnect(stream));
        Assert.Equal(0, _host.TimersFreed);
        _engine.Release(stream);
    }

    [Fact]
    public void RecordStreamsAndUnknownStreams_StayWithTheRealLibrary()
    {
        using TestLayer t = Install();
        nint record = NewStream(Context, PulsePlaybackStream.Float32, MixerCore.SampleRate, 1);
        _engine.RecordConnecting(record, null);
        Assert.Null(_engine.Taken(record));

        // A callback on a stream that is no longer pending, or was never seen, still reaches the real stream.
        Assert.False(_engine.TakeCallback(record, StateCallback, write: false));
        Assert.False(_engine.TakeCallback(0x5555, StateCallback, write: false));

        // A stream DENICE never saw created, or a record stream, is connected and disconnected by the real library.
        Assert.Null(_engine.ConnectPlayback(0x5555, null, null, 0));
        Assert.Null(_engine.ConnectPlayback(record, null, null, 0));
        Assert.False(_engine.Disconnect(record));
        _engine.Release(record);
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

    // The stream's handle as the redirection hands it to the target: equal for the same stream.
    private static PulseEngineStream Stream(nint stream) => new(stream);

    // The test's layer: the fake calls through Chromium's functions and the mixer core; then libcef.so's lookups are
    // resolved for every redirected name, and Chromium's context is created.
    private TestLayer Install()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.Use<IPulseEngineCalls>(_host);
        t.Use(_core);
        foreach (string name in FakeEngineCalls.Names)
        {
            Assert.Equal(FakeEngineCalls.Replacements[name], _engine.Resolve(name, 0x9000));
        }

        _engine.ContextCreated(Context, Api, "c");
        return t;
    }

    private nint NewStream(nint context, int format, int rate, byte channels)
    {
        nint stream = _nextStream++;
        _engine.StreamCreated(stream, context, "s", new PulseSampleSpec { Format = format, Rate = (uint)rate, Channels = channels });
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

    /// <summary>The PulseAudio owner's calls through Chromium's functions: records each one.</summary>
    private sealed class FakeEngineCalls : IPulseEngineCalls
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

        internal static readonly FrozenDictionary<string, nint> Replacements =
            Names.Select((name, index) => (name, index)).ToFrozenDictionary(pair => pair.name, pair => (nint)(0x100 + pair.index), StringComparer.Ordinal);

        internal Action<nint, int> Requested { get; set; } = (_, _) => { };

        internal List<nint> Cleared { get; } = [];

        internal List<PulseCallback> Notified { get; } = [];

        internal List<TimerEvent> Timers { get; } = [];

        internal int TimersFreed { get; private set; }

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

    /// <summary>The ALSA owner the install hands the image to.</summary>
    /// <summary>The registered mixer, except that every source's leave fails.</summary>
    private sealed class LeaveFailingMixer(IMixer real) : IMixer
    {
        internal const string Failure = "the mixer could not take the stream out";

        public CallbackFailures Failures => real.Failures;

        public long Cycles => real.Cycles;

        public Action? MainThreadTick
        {
            get => real.MainThreadTick;
            set => real.MainThreadTick = value;
        }

        public long SpeechFramesQueued => real.SpeechFramesQueued;

        public long SpeechFramesDone => real.SpeechFramesDone;

        public IMixerClaim Register(IMixerSource source) => real.Register(source);

        public void Unregister(IMixerSource source) => throw new RedirectionException(Failure);

        public void QueueSpeech(float[] samples) => real.QueueSpeech(samples);

        public void HoldSpeech(bool held) => real.HoldSpeech(held);

        public void ClearSpeech() => real.ClearSpeech();

        public void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds) => real.RenderCycle(left, right, hostNanoseconds);

        public void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds, long captureNanoseconds, long silentThroughNanoseconds) =>
            real.RenderCycle(left, right, hostNanoseconds, captureNanoseconds, silentThroughNanoseconds);
    }

    private sealed class FakeAlsaOwner : IAlsaRedirectionHost
    {
        internal ElfJumpSlots? Image { get; private set; }

        internal IAlsaRedirectionTarget? Target { get; private set; }

        public IReadOnlyCollection<string> Redirect(ElfJumpSlots image, IAlsaRedirectionTarget target)
        {
            Image = image;
            Target = target;
            return [];
        }
    }
}
