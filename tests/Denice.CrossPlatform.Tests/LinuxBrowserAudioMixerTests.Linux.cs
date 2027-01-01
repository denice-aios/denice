// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux mixer output's choice and the browser mixer's lifetime, with a test PulseAudio server and ALSA device in place
/// of the native libraries: the server's playback stream when a PulseAudio-compatible server answers, the ALSA device
/// otherwise, and a start that fails before the browser when the output cannot start.
/// </summary>
public sealed class LinuxBrowserAudioMixerTests
{
    // Short waits end at once on a clock that stands still, so a start's first-cycle wait never times out on a slow host.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();
    private readonly TestServer _server = new();
    private readonly TestDevice _device = new();
    private readonly Notes _notes = new();

    [Fact]
    public void Start_UsesTheServerOutputWhenAServerAnswers_AndPlaysTheCoreFromItsFirstCycle()
    {
        using TestLayer t = Begin();
        var mixer = new BrowserMixer();
        Assert.False(mixer.IsStarted);

        mixer.Start(_clock);

        Assert.True(mixer.IsStarted);
        Assert.Equal(0, _device.Opened);
        Assert.Contains("DENICE mixer output: libpulse playback stream on the default sink, 48 kHz float stereo", _notes.Texts);
        Assert.True(_server.Written > 0);
        Assert.True(ServiceLookup.Get<MixerCore>().Cycles > 0);
        Assert.Throws<InvalidOperationException>(() => mixer.Start(_clock));
        mixer.Dispose();
        Assert.Equal(["StreamDisconnect", "StreamUnref", "ContextDisconnect", "ContextUnref", "MainloopStop", "MainloopFree"], _server.Released);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PulseCaptureKeepsSamplesAndSourceSilenceAtTheirPositionsWhenCallbacksBunch(bool sourcePauses)
    {
        const int frames = 240;

        // Relative callback times from the first impaired ramp on the Azure T4. The second and third callbacks are 0.199 ms apart.
        long[] arrivals = [0, 116_380, 118_367, 150_221, 200_273];
        var clock = new FakeTimeProvider(DateTimeOffset.MinValue.AddSeconds(1));
        using TestLayer t = Begin(clock: clock);
        long origin = clock.GetTimestamp();
        RecordingAudioTimeline timeline = RecordingAudioTimeline.Create(() => origin);
        var recorded = new List<float>();
        IPlatformBrowserAudioSink sink = DelegatingAudioSink.Create(
            (_, _) => timeline.BeginStream(),
            (pcm, count, pts) =>
            {
                RecordingAudioTimeline.Placement placement = timeline.Place(pts, count, MixerCore.SampleRate, recorded.Count);
                Assert.Equal(0, placement.TrimmedFrames);
                ExtendSilenceTo(placement.Position);
                recorded.AddRange(pcm[..count].ToArray());
                timeline.Advance(placement.Position, count);
            },
            () => timeline.EndStream(),
            Assert.Fail,
            pts => ExtendSilenceTo(timeline.SilentThrough(pts)));

        var expected = new float[arrivals.Length * frames];
        using var mixer = new BrowserMixer();
        MixerCore core = ServiceLookup.Get<MixerCore>();
        for (int block = 0; block < arrivals.Length; block++)
        {
            if (!sourcePauses || block is not (1 or 2))
            {
                int offset = block * frames;
                Span<float> part = expected.AsSpan(offset, frames);
                for (int sample = 0; sample < part.Length; sample++)
                {
                    part[sample] = (offset + sample + 1f) / expected.Length;
                }

                core.QueueSpeech(part.ToArray());
            }

            if (block == 0)
            {
                mixer.Start(clock);
            }
            else
            {
                clock.Advance(TimeSpan.FromTicks(arrivals[block] - arrivals[block - 1]));
                _server.RequestPlayback(frames);
            }

            core.DrainTo(sink);
        }

        Assert.Equal(expected, recorded.ToArray());
        Assert.Equal(0, timeline.GapSamples);
        Assert.Equal(0, core.Reanchors);

        void ExtendSilenceTo(long position) => recorded.AddRange(Enumerable.Repeat(0f, checked((int)position - recorded.Count)));
    }

    [Fact]
    public async Task Start_UsesTheDeviceOutputWhenNoServerAnswers()
    {
        using TestLayer t = Begin();
        _server.Installed = false;
        var mixer = new BrowserMixer();

        mixer.Start(_clock);

        Assert.Equal(1, _device.Opened);
        Assert.True(_device.Writes > 0);
        Assert.Contains("DENICE mixer output: ALSA playback PCM on default, 48 kHz float stereo", _notes.Texts);
        mixer.Dispose();
        long stopped = _device.Writes;
        await Task.Delay(TimeSpan.FromMilliseconds(20), _clock);
        Assert.Equal(stopped, _device.Writes);
        Assert.True(_device.Closed);
        Assert.False(mixer.IsStarted);
    }

    [Theory]
    [InlineData(240, null, null)]
    [InlineData(100, null, "The ALSA default device took 100 of 240 frames; the rest of the cycle was not played.")]
    [InlineData(0, null, "The ALSA default device took 0 of 240 frames; the rest of the cycle was not played.")]
    [InlineData(-32, null, "The ALSA default device refused a write (-32).")]
    [InlineData(-32, -32L, "The ALSA default device refused a write (-32).")]
    public void TheDeviceOutput_CountsAShortZeroOrRefusedWriteAsAnOutputFailure_AndAFullWriteAsNone(long firstWrite, long? fourthWrite, string? failure)
    {
        // Full, short, zero and refused first writes: every frame the device did not take is a confirmed output loss for the
        // mixer output check, recorded once for the outage; a full write records nothing, and only a full write's frames are
        // the output's accepted frames. After full writes end an outage, a refused fourth write is the next outage's failure.
        using TestLayer t = Begin().RecordsCallbackFailures();
        _server.Installed = false;
        _device.FirstWrite = firstWrite;
        _device.FourthWrite = fourthWrite;
        var mixer = new BrowserMixer();
        IMixerOutput output = ServiceLookup.Get<IMixerOutput>();

        mixer.Start(_clock);
        Assert.True(SpinWait.SpinUntil(() => _device.Writes >= 5 && output.AcceptedFrames >= 3 * 240, TimeSpan.FromSeconds(10)), "the device took five writes and three whole cycles");
        long accepted = output.AcceptedFrames;
        long writes = _device.Writes;
        mixer.Dispose();

        MixerCore core = ServiceLookup.Get<MixerCore>();
        int outages = (failure is null ? 0 : 1) + (fourthWrite is null ? 0 : 1);
        Assert.Equal(0, accepted % 240);
        Assert.True(accepted <= (writes - outages) * 240, "only whole writes are accepted frames");
        Assert.Equal(outages, core.OutputFailures);
        Assert.Equal(failure, core.OutputFailure);
    }

    [Fact]
    public void TheServerOutput_AcceptsOnlyTheFramesTheServerTook_AndOffersTheFirstRefusedWriteOfEachOutage()
    {
        // The server takes the first cycle; then it refuses writes the mixer still rendered: no frames are accepted and the
        // outage's first refusal is the output's one failure. A write it takes again adds its frames and ends the outage, so
        // the next refusal is offered again.
        using TestLayer t = Begin().RecordsCallbackFailures();
        var mixer = new BrowserMixer();
        mixer.Start(_clock);
        IMixerOutput output = ServiceLookup.Get<IMixerOutput>();
        MixerCore core = ServiceLookup.Get<MixerCore>();
        long accepted = output.AcceptedFrames;
        Assert.Equal(_server.Written / (2 * sizeof(float)), accepted);

        _server.Refuses = true;
        long cycles = core.Cycles;
        _server.RequestPlayback(240);
        _server.RequestPlayback(240);
        Assert.True(core.Cycles > cycles, "the mixer rendered the refused writes");
        Assert.Equal(accepted, output.AcceptedFrames);
        Assert.Equal(1, core.OutputFailures);

        _server.Refuses = false;
        _server.RequestPlayback(240);
        Assert.Equal(accepted + 240, output.AcceptedFrames);

        _server.Refuses = true;
        _server.RequestPlayback(240);
        Assert.Equal(2, core.OutputFailures);
        Assert.Equal("PulseAudio refused a playback write; the browser audio output could not be written.", core.OutputFailure);
        mixer.Dispose();
    }

    [Fact]
    public void Start_WhenTheOutputCannotStart_ThrowsAndReleasesIt()
    {
        using var failing = new FailingOutput();
        using TestLayer t = Begin(failing);
        using var mixer = new BrowserMixer();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => mixer.Start(_clock));

        Assert.Equal("no device", error.Message);
        Assert.True(failing.Stopped);
        Assert.False(mixer.IsStarted);
    }

    [Fact]
    public void ANewMixerIsNotStarted_AndItsStartNeedsAClock()
    {
        using TestLayer t = Begin();
        using var unstarted = new BrowserMixer();

        Assert.Throws<ArgumentNullException>(() => unstarted.Start(null!));
        Assert.False(unstarted.IsStarted);
    }

    [Theory]
    [InlineData(0, "Pending")]
    [InlineData(1, "Pending")]
    [InlineData(2, "Pending")]
    [InlineData(3, "Pending")]
    [InlineData(4, "Ready")]
    [InlineData(5, "Refused")]
    [InlineData(6, "Refused")]
    public void ServerAnswer_IsReadyOnlyForAReadyContextAndRefusedForAFailedOrTerminatedOne(int state, string expected) =>
        Assert.Equal(expected, PulseConnection.Classify(state).ToString());

    [Fact]
    public void TheLinuxBrowserStartsClosed_AndItsRedirectionCountsPulseAndAlsaStreams()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IPlatformBrowser browser = ServiceLookup.Get<IPlatformBrowser>();

        browser.Pump();
        browser.Shutdown();

        Assert.IsType<CefPlatformBrowser>(browser);
        Assert.True(browser.IsClosed);
        Assert.False(browser.IsReady);
        Assert.IsType<LinuxBrowserAudioRedirection>(ServiceLookup.Get<IBrowserAudioRedirection>());
        Assert.Equal(0, ServiceLookup.Get<IBrowserAudioRedirection>().OpenStreams);
    }

    // The Linux mixer output over the native library's own PulseAudio client on the test server, the test device, the mixer core it plays, the run's clock and the trace.
    /// <summary>Begins the test's layer: the Linux output over the fake server and device, or <paramref name="output"/>.</summary>
    /// <param name="output">An output that replaces the Linux one, or <see langword="null"/>.</param>
    /// <param name="clock">The run clock, or the fixture's instant wait clock.</param>
    /// <returns>The layer.</returns>
    private TestLayer Begin(IMixerOutput? output = null, TimeProvider? clock = null)
    {
        TestLayer t = TestLookup.Begin(Unfaked.Fail);
        t.Use<TimeProvider>(clock ?? _clock);
        t.Use<IPulseAudio>(_server).Use<IAlsaPcm>(_device).Use<IRedirectionProbe>(_notes).Shared<IAudioTrace>(_ => new AudioTrace());
        t.Shared<IPulseClient>(_ => new PulseClient());
        t.Shared(_ => new MixerCore()).Shared<IMixer>(l => l.Get<MixerCore>());
        _ = output is null ? t.Shared<IMixerOutput>(_ => new LinuxMixerOutput()) : t.Use(output);
        return t;
    }

    /// <summary>An output whose device cannot start.</summary>
    private sealed class FailingOutput : IMixerOutput
    {
        public long AcceptedFrames => 0;

        internal bool Stopped { get; private set; }

        public void Open(IMixerRender render, TimeProvider clock) => throw new InvalidOperationException("no device");

        public void Close() => Stopped = true;

        public void Dispose() => Close();
    }

    /// <summary>The trace notes the outputs write.</summary>
    private sealed class Notes : IRedirectionProbe
    {
        private readonly Lock _gate = new();
        private readonly List<string> _texts = [];

        internal List<string> Texts
        {
            get
            {
                lock (_gate)
                {
                    return [.. _texts];
                }
            }
        }

        public void Note(string text)
        {
            lock (_gate)
            {
                _texts.Add(text);
            }
        }

        public void Count(string name, long amount)
        {
        }

        public void RecordCall(Handle stream, string name, string? detail)
        {
        }

        public void OwnHandle(Handle stream)
        {
        }
    }

    /// <summary>
    /// A PulseAudio-compatible server that answers at once: the context and the playback stream become ready, and the
    /// stream's first state query asks the writer for one mixer cycle, as the server's write callback does. With
    /// <see cref="Installed"/> off, libpulse is missing.
    /// </summary>
    private sealed class TestServer : IPulseAudio
    {
        private const nint Mainloop = 0x10;
        private const nint Context = 0x20;
        private const nint Stream = 0x30;
        private IPulseStreamWriter? _writer;
        private long _written;

        internal bool Installed { get; set; } = true;

        /// <summary>Gets or sets a value indicating whether the server refuses each write after its buffer was filled.</summary>
        internal bool Refuses { get; set; }

        internal long Written => Interlocked.Read(ref _written);

        internal List<string> Released { get; } = [];

        public PulseTimeValue Now(ulong later) => default;

        public void SetEnvironment(string name, string value) => throw Unused();

        public nint MainloopNew() => Installed ? Mainloop : throw new DllNotFoundException("libpulse.so.0");

        public void MainloopFree(nint mainloop) => Released.Add(nameof(MainloopFree));

        public int MainloopStart(nint mainloop) => 0;

        public void MainloopStop(nint mainloop) => Released.Add(nameof(MainloopStop));

        public void MainloopLock(nint mainloop)
        {
        }

        public void MainloopUnlock(nint mainloop)
        {
        }

        public void MainloopSignal(nint mainloop, int waitForAccept) => throw Unused();

        public nint MainloopGetApi(nint mainloop) => 0x11;

        public nint ContextNew(nint api, string name) => Context;

        public void ContextSignalOnStateChange(nint context, nint mainloop)
        {
        }

        public int ContextConnect(nint context, nint server, int flags, nint api) => 0;

        public int ContextGetState(nint context) => 4;

        public int ContextErrno(nint context) => 0;

        public void ContextDisconnect(nint context) => Released.Add(nameof(ContextDisconnect));

        public void ContextUnref(nint context) => Released.Add(nameof(ContextUnref));

        public nint StreamNew(nint context, string name, in PulseSampleSpec spec) => Stream;

        public void StreamSignalOnStateChange(nint stream, nint mainloop)
        {
        }

        public void StreamSetWriter(nint stream, IPulseStreamWriter writer) => _writer = writer;

        public void StreamSetReader(nint stream, IPulseStreamReader reader) => throw Unused();

        public int StreamConnectPlayback(nint stream, in PulseBufferAttributes attributes, uint flags) => 0;

        public int StreamGetState(nint stream)
        {
            if (Written == 0)
            {
                RequestPlayback(240);
            }

            return 2;
        }

        public int StreamWriteInterleaved(nint stream, int bytes, IPulseStreamWriter writer)
        {
            writer.Fill(new float[bytes / sizeof(float)]);
            if (Refuses)
            {
                return -1;
            }

            _ = Interlocked.Add(ref _written, bytes);
            return bytes;
        }

        public int StreamConnectRecord(nint stream, string device, in PulseBufferAttributes attributes, uint flags) => throw Unused();

        public void StreamDrain(nint stream, IPulseStreamReader reader) => throw Unused();

        public nint ContextListModules(nint context, nint mainloop, Action<PulseModuleInfo> listed) => throw Unused();

        public nint ContextLoadModule(nint context, string name, string argument, nint mainloop, Action<uint> loaded) => throw Unused();

        public nint ContextUnloadModule(nint context, uint index, nint mainloop) => throw Unused();

        public int OperationGetState(nint operation) => throw Unused();

        public void OperationUnref(nint operation) => throw Unused();

        public int StreamDisconnect(nint stream)
        {
            Released.Add(nameof(StreamDisconnect));
            return 0;
        }

        public void StreamUnref(nint stream) => Released.Add(nameof(StreamUnref));

        internal void RequestPlayback(int frames) => _writer!.WriteRequested(Stream, frames * 2 * sizeof(float));

        private static NotSupportedException Unused() => new("The mixer output does not use this PulseAudio call.");
    }

    /// <summary>An ALSA default device that opens, takes 48 kHz float stereo and accepts every write but the first and fourth.</summary>
    private sealed class TestDevice : IAlsaPcm
    {
        private long _writes;

        /// <summary>Gets or sets what the first write returns, frames taken or a negative error; null takes every frame.</summary>
        internal long? FirstWrite { get; set; }

        /// <summary>Gets or sets what the fourth write returns, frames taken or a negative error; null takes every frame.</summary>
        internal long? FourthWrite { get; set; }

        internal int Opened { get; private set; }

        internal bool Closed { get; private set; }

        internal long Writes => Interlocked.Read(ref _writes);

        public int OpenPlayback(string name, out Handle? pcm)
        {
            Opened++;
            pcm = new AlsaPlayback(0x40);
            return 0;
        }

        public int SetParams(Handle pcm, int format, int access, uint channels, uint rate, bool resample, uint latency) => 0;

        public long WriteInterleaved(Handle pcm, ReadOnlySpan<float> interleaved, int channels) =>
            Interlocked.Increment(ref _writes) switch
            {
                1 when FirstWrite is { } first => first,
                4 when FourthWrite is { } fourth => fourth,
                _ => interleaved.Length / channels,
            };

        public int Recover(Handle pcm, int failure) => 0;

        public int Drop(Handle pcm) => 0;

        public int Close(Handle pcm)
        {
            Closed = true;
            return 0;
        }
    }
}
