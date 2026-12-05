// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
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

    // The Linux mixer output over the test server and device, the mixer core it plays, the run's clock and the trace.
    /// <summary>Begins the test's layer: the Linux output over the fake server and device, or <paramref name="output"/>.</summary>
    /// <param name="output">An output that replaces the Linux one, or <see langword="null"/>.</param>
    /// <returns>The layer.</returns>
    private TestLayer Begin(IMixerOutput? output = null)
    {
        TestLayer t = TestLookup.Begin(Unfaked.Fail);
        t.Use<TimeProvider>(_clock);
        t.Use<IPulseAudio>(_server).Use<IAlsaPcm>(_device).Use<IRedirectionProbe>(_notes);
        t.Shared(_ => new MixerCore());
        _ = output is null ? t.Shared<IMixerOutput>(_ => new LinuxMixerOutput()) : t.Use(output);
        return t;
    }

    /// <summary>An output whose device cannot start.</summary>
    private sealed class FailingOutput : IMixerOutput
    {
        internal bool Stopped { get; private set; }

        public void Start(IMixerRender render, TimeProvider clock) => throw new InvalidOperationException("no device");

        public void Stop() => Stopped = true;

        public void Dispose() => Stop();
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

        public void Call(nint handle, string call, string? detail)
        {
        }

        public void OwnHandle(nint handle)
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
                _writer!.WriteRequested(stream, 240 * 2 * sizeof(float));
            }

            return 2;
        }

        public int StreamWriteInterleaved(nint stream, int bytes, IPulseStreamWriter writer)
        {
            writer.Fill(new float[bytes / sizeof(float)]);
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

        private static NotSupportedException Unused() => new("The mixer output does not use this PulseAudio call.");
    }

    /// <summary>An ALSA default device that opens, takes 48 kHz float stereo and accepts every write.</summary>
    private sealed class TestDevice : IAlsaPcm
    {
        private long _writes;

        internal int Opened { get; private set; }

        internal bool Closed { get; private set; }

        internal long Writes => Interlocked.Read(ref _writes);

        public int OpenPlayback(string name, out nint pcm)
        {
            Opened++;
            pcm = 0x40;
            return 0;
        }

        public int SetParams(nint pcm, int format, int access, uint channels, uint rate, bool resample, uint latency) => 0;

        public long WriteInterleaved(nint pcm, ReadOnlySpan<float> interleaved, int channels)
        {
            _ = Interlocked.Increment(ref _writes);
            return interleaved.Length / channels;
        }

        public int Recover(nint pcm, int error) => 0;

        public int Drop(nint pcm) => 0;

        public int Close(nint pcm)
        {
            Closed = true;
            return 0;
        }
    }
}
