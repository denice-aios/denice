// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Engine;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An OS with no OS for the one desktop run: a test layer, begun by the test that makes it, holding a scripted browser, a
/// fake window, a fake encoder, an inline frame runner, a logged mixer output and page speech, its own mixer, a run control and a
/// fresh desktop run, so the run under test gets every OS part from the lookup as it does in production. Every call the run makes
/// on them is written to one ordered event log, so the run's start and stop order is asserted on every OS. Any other
/// service the run asks for fails by name. Disposing it ends the layer.
/// </summary>
internal sealed class FakeDesktopHost : IDisposable
{
    private readonly TestLayer _layer;
    private readonly List<HostSound> _heard = [];
    private readonly InlineFrameRunner _frames;
    private readonly LoggedOutput _output;

    private FakeDesktopHost(TimeProvider clock)
    {
        Script.Events = Events;
        Encoder.Events = Events;
        Window = new FakeDesktopWindow(Events);
        _frames = new InlineFrameRunner(Window);
        _output = new LoggedOutput(this);

        // The desktop run under test, fresh for this test, is the run, the frame sink and the audio sink the lookup gives.
        IPlatformDesktop desktop = new DesktopRun();
        Desktop = desktop;
        FrameSink = (IPlatformBrowserFrameSink)desktop;
        AudioSink = (IPlatformBrowserAudioSink)desktop;
        _layer = TestLookup.Begin(Unfaked.Fail)
            .RecordsCallbackFailures()
            .Use(clock)
            .Use<IDesktopWindow>(Window)
            .Use<IVideoEncoder>(Encoder)
            .Use<IFrameRunner>(_frames)
            .Use(Script.Browser())
            .Use<IPageSpeech>(new LoggedSpeech(Events))
            .Use<IMixerOutput>(_output)
            .Shared(_ => new MixerCore())
            .Shared(_ => new BrowserMixer())
            .Shared<IRunControl>(_ => new RunControl())
            .Use(Desktop)
            .Use(FrameSink)
            .Use(AudioSink);
    }

    /// <summary>Gets how long an import waits for a free picture in frames the tests make: long, so only a stuck GPU reaches it.</summary>
    internal static TimeSpan PictureTimeout { get; } = TimeSpan.FromSeconds(5);

    /// <summary>Gets the desktop run under test, fresh for this test.</summary>
    internal IPlatformDesktop Desktop { get; }

    /// <summary>Gets the desktop run under test as the browser's frame sink.</summary>
    internal IPlatformBrowserFrameSink FrameSink { get; }

    /// <summary>Gets the desktop run under test as the browser's audio sink.</summary>
    internal IPlatformBrowserAudioSink AudioSink { get; }

    internal List<string> Events { get; } = [];

    internal DesktopBrowserScript Script { get; } = new();

    internal FakeDesktopWindow Window { get; }

    internal FakeVideoEncoder Encoder { get; } = new();

    internal Exception? AudioFailure { get; set; }

    /// <summary>
    /// Gets the host sounds the run played through its mixer, in order: the mixer is rendered until every queued sound has
    /// been mixed, and the mixed samples are matched to the known sounds.
    /// </summary>
    internal IReadOnlyList<HostSound> Sounds
    {
        get
        {
            Drain(ServiceLookup.Get<MixerCore>(), _heard);
            return _heard;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _layer.Dispose();
        Encoder.Release();
        _frames.Dispose();
        _output.Dispose();
    }

    /// <summary>
    /// Begins a test's fake host: its layer is current for the rest of the test's flow, which disposes it. Its browser
    /// closes one pump after a close is requested.
    /// </summary>
    /// <param name="clock">The run's clock, which the test keeps and advances.</param>
    /// <returns>The host.</returns>
    internal static FakeDesktopHost Begin(TimeProvider clock)
    {
        var host = new FakeDesktopHost(clock);
        host.Script.ClosesAfterPumps = 1;
        return host;
    }

    /// <summary>
    /// Creates frames over the fake window, which then refuses and records every call made under the frames' lock.
    /// </summary>
    /// <param name="recording">The recording pipeline.</param>
    /// <param name="statistics">The counters.</param>
    /// <param name="show">The boot show.</param>
    /// <returns>The frames.</returns>
    internal DesktopFrames CreateFrames(RecordingPipeline recording, FrameStatistics statistics, BootShow show)
    {
        DesktopFrames frames = DesktopFrames.Create(Window, recording, statistics, show, PictureTimeout);
        Window.Frames = frames;
        return frames;
    }

    /// <summary>
    /// Renders the mixer until no host sound is left to mix, and adds each whole sound its mixed samples are, in order.
    /// No browser stream is registered, so every mixed sample is a host sound's.
    /// </summary>
    private static void Drain(MixerCore mixer, List<HostSound> heard)
    {
        HostSound[] known = [HostSound.Inviting, HostSound.InvitingReduced];
        var left = new float[MixerCore.MaximumCycleFrames];
        var right = new float[MixerCore.MaximumCycleFrames];
        var mixed = new List<float>();
        long before;
        do
        {
            before = mixer.HostSoundFramesMixed;
            mixer.RenderCycle(left, right, 0);
            mixed.AddRange(left.AsSpan(0, (int)(mixer.HostSoundFramesMixed - before)));
        }
        while (mixer.HostSoundFramesMixed > before);

        int offset = 0;
        while (offset < mixed.Count)
        {
            int start = offset;
            HostSound sound = known.FirstOrDefault(candidate => candidate.Frames <= mixed.Count - start && candidate.Left.SequenceEqual(mixed.GetRange(start, candidate.Frames).ToArray()))
                ?? throw new InvalidOperationException($"The mixer played {mixed.Count - start} frames that are not a known host sound.");
            heard.Add(sound);
            offset += sound.Frames;
        }
    }

    /// <summary>Records the page speech's start and stop in the event log.</summary>
    private sealed class LoggedSpeech(List<string> events) : IPageSpeech
    {
        public string? ExtensionDirectory => null;

        public void Start(IApplicationSession application, TimeProvider clock) => events.Add("speech start");

        public void Stop() => events.Add("speech stop");
    }

    /// <summary>Records the mixer output's start and stop in the event log; a scripted failure fails the start.</summary>
    private sealed class LoggedOutput(FakeDesktopHost host) : IMixerOutput
    {
        public void Start(IMixerRender render, TimeProvider clock)
        {
            host.Events.Add("audio start");
            if (host.AudioFailure is { } failure)
            {
                throw failure;
            }
        }

        public void Stop() => host.Events.Add("audio release");

        public void Dispose()
        {
            // The host owns the fake: the run stops it.
        }
    }
}
