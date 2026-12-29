// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.Desktop.Startup;
using Denice.Engine;
using Denice.TestHelpers;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An OS with no OS for the one desktop run: a test layer, begun by the test that makes it, holding a scripted browser, a
/// fake window, a fake encoder, an inline frame runner (a frames thread a test makes waits on the test's clock and records
/// its raised priority), a logged mixer output and page speech, the OS's Reduce Motion
/// setting, its own mixer, a run control and a fresh desktop run, so the run under test gets every OS part from the lookup
/// as it does in production. Every call the run makes on them is written to one ordered event log, so the run's start and
/// stop order is asserted on every OS. Any other service the run asks for fails by name. Disposing it ends the layer.
/// </summary>
internal sealed class FakeDesktopHost : IDisposable
{
    private const long NanosecondsPerSecond = 1_000_000_000;
    private const int DrainLimitSeconds = 60;
    private const int Cycle = 480;
    private readonly TestLayer _layer;
    private readonly TimeProvider _clock;
    private readonly List<Heard> _heard = [];
    private readonly List<float> _mixed = [];
    private readonly InlineFrameRunner _frames;
    private readonly LoggedOutput _output;
    private long? _firstMixed;

    private FakeDesktopHost(TimeProvider clock)
    {
        _clock = clock;
        ThreadWait = new ClockThreadWait(clock);
        Script.Events = Events;
        Script.OnPump = RenderToNow;
        Encoder.Events = Events;
        Window = new FakeDesktopWindow(Events);
        _frames = new InlineFrameRunner(Window);
        _output = new LoggedOutput(this);

        // The desktop run under test, fresh for this test, is the run, the frame sink and the audio sink the lookup gives.
        IPlatformDesktop desktop = new DesktopRun();
        Desktop = desktop;
        FrameSink = (IPlatformBrowserFrameSink)desktop;
        AudioSink = (IPlatformBrowserAudioSink)desktop;

        // An import waits for a free picture at most the fixed browser GPU copy timeout (10 s): long, so only a stuck GPU reaches it.
        _layer = FakeUserDataFolder.Use(TestLookup.Begin(Unfaked.Fail))
            .RecordsCallbackFailures()
            .Use(clock)
            .Use(RecordingStatus.Create(Status))
            .Use(Console.Console)
            .Use(TestRunClock.Create(clock))
            .Use<IDesktopWindow>(Window)
            .Use<IWindowFrames>(Window)
            .Use<IVideoEncoder>(Encoder)
            .Use<IFrameRunner>(_frames)
            .Use<IThreadWait>(ThreadWait)
            .Use<IDisplayThreadPriority>(Priority)
            .Use(Script.Browser())
            .Shared(_ => new ApplicationPageWatch())
            .Shared(_ => new DesktopRunSession())
            .Use<IPageSpeech>(new LoggedSpeech(Events))
            .Use<IMixerOutput>(_output)
            .Use<ILeadInPage>(LeadPage)
            .Use(FixedGuidFactory.Create())
            .Add<IStartupStep>(new StatusStep(IStatus.WebEngineGraphics))
            .Add<IStartupStep>(new StatusStep(IStatus.WebServerApplication))
            .Add<IStartupStep>(new StatusStep(IStatus.WebEnginePage))
            .Add<IStartupStep>(new BrowserAudioStep())
            .Add<IStartupStep>(new MixerOutputStep())
            .Use<IReduceMotionSetting>(Motion)
            .Use(ThreadsOnlyMachine.Create(new MachineFact<int>(4)))
            .Shared(_ => new MotionPreference())
            .Shared(_ => new OrbStack())
            .Shared(_ => new MainCamera())
            .Use<IOrbCameras>(new OrbCameras())
            .Shared(_ => new MixerCore())
            .Shared<IMixer>(l => l.Get<MixerCore>())
            .Shared(_ => new BrowserMixer())
            .Shared<IRunControl>(_ => new RunControl())
            .Shared<StartupOwner>(_ => new StartupOwner(StartupLimit))
            .Shared<IStartupOnline>(_ => new StartupOnline())
            .Use(Desktop)
            .Use(FrameSink)
            .Use(AudioSink);
    }

    /// <summary>Gets the run output the desktop writes, such as the orb's Degraded lines.</summary>
    internal RecordingConsole Console { get; } = new();

    /// <summary>Gets the host's test layer, for the settings a test gives the run (<see cref="TestLayer.Settings"/>).</summary>
    internal TestLayer Layer => _layer;

    /// <summary>Gets the desktop run under test, fresh for this test.</summary>
    internal IPlatformDesktop Desktop { get; }

    /// <summary>Gets the desktop run under test as the browser's frame sink.</summary>
    internal IPlatformBrowserFrameSink FrameSink { get; }

    /// <summary>Gets the desktop run under test as the browser's audio sink.</summary>
    internal IPlatformBrowserAudioSink AudioSink { get; }

    /// <summary>Gets the frame runner the run uses: frames rendered on the main thread's ticks.</summary>
    internal InlineFrameRunner FrameRunner => _frames;

    internal List<string> Events { get; } = [];

    /// <summary>Gets the reports the status door took: no part is Down unless a test reports one.</summary>
    internal StatusLog Status { get; } = new();

    internal DesktopBrowserScript Script { get; } = new();

    /// <summary>Gets the application page as it plays the start's warm-up lead in the browser.</summary>
    internal FakeLeadInPage LeadPage { get; } = new();

    /// <summary>Gets or sets a value indicating whether the audio output renders the mixer while the run goes on; off, no cycle runs.</summary>
    internal bool MixerRuns { get; set; } = true;

    /// <summary>
    /// Gets or sets the time limit the run's start owner is made with, before the run begins; null, as in production, for none.
    /// </summary>
    internal TimeSpan? StartupLimit { get; set; }

    /// <summary>Gets the OS's Reduce Motion setting the run reads: off unless a test turns it on.</summary>
    internal FakeReduceMotionSetting Motion { get; } = new();

    internal FakeDesktopWindow Window { get; }

    /// <summary>Gets the wait of a frames thread a test makes: on the test's clock.</summary>
    internal ClockThreadWait ThreadWait { get; }

    /// <summary>Gets the OS's display priority a frames thread raises itself to: recorded, never changed.</summary>
    internal RecordedThreadPriority Priority { get; } = new();

    internal FakeVideoEncoder Encoder { get; } = new();

    internal Exception? AudioFailure { get; set; }

    /// <summary>
    /// Gets the host sounds the run played through its mixer, in order: the mixer is rendered on the run's clock from now
    /// until every queued sound has been mixed, and the mixed samples are matched to the known sounds.
    /// </summary>
    internal IReadOnlyList<HostSound> Sounds
    {
        get
        {
            Drain(ServiceLookup.Get<MixerCore>());
            return _heard.ConvertAll(heard => heard.Sound);
        }
    }

    /// <summary>Gets when each host sound in <see cref="Sounds"/> started, in host nanoseconds of the mixer's cycles.</summary>
    internal IReadOnlyList<long> SoundStarts
    {
        get
        {
            Drain(ServiceLookup.Get<MixerCore>());
            return _heard.ConvertAll(heard => heard.StartNanoseconds);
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
    /// Reports every status part Up, as the web engine's graphics, the application server and the page each report once they
    /// work, so the start's steps other than the browser's audio are proven.
    /// </summary>
    internal static void ReportPartsUp()
    {
        foreach (string part in IStatus.Parts)
        {
            ServiceLookup.Get<IStatus>().Report(part, PartState.Up, "up in the test");
        }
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
    /// Renders the mixer on, as <see cref="Sounds"/> does, until no host sound or warm-up hit is left, and says whether every
    /// frame it mixed from a moment on is silent: nothing of a cancelled or failed start is heard after it, delayed or live.
    /// </summary>
    /// <param name="seconds">The moment, in seconds on the run's clock from the first mixed frame.</param>
    /// <returns>Whether the mix is silent from then on.</returns>
    internal bool SilentFrom(double seconds)
    {
        MixerCore mixer = ServiceLookup.Get<MixerCore>();
        long first = _firstMixed ??= FrameClock.Nanoseconds(_clock.GetTimestamp());
        while (!mixer.HostSoundsPlayed && _mixed.Count < MixerCore.SampleRate * DrainLimitSeconds)
        {
            RenderCycle(mixer, first);
        }

        int from = (int)Math.Min(_mixed.Count, seconds * MixerCore.SampleRate);
        return CollectionsMarshal.AsSpan(_mixed)[from..].IndexOfAnyExcept(0f) < 0;
    }

    /// <summary>
    /// Creates frames over the fake window, which then refuses and records every call made under the frames' lock.
    /// </summary>
    /// <param name="recording">The recording pipeline.</param>
    /// <param name="statistics">The counters.</param>
    /// <param name="show">The boot show.</param>
    /// <param name="composition">The fixed composition size, or <see langword="null"/> to follow the window.</param>
    /// <returns>The frames.</returns>
    internal DesktopFrames CreateFrames(RecordingPipeline recording, FrameStatistics statistics, BootShow show, SKSizeI? composition = null)
    {
        DesktopFrames frames = DesktopFrames.Create(Window, recording, statistics, show, composition);
        Window.Frames = frames;
        return frames;
    }

    /// <summary>Whether the mixed samples hold the whole sound from a frame at or after the end of the last one found.</summary>
    private static bool Matches(List<float> mixed, HostSound candidate, int start, int from) =>
        start >= from && candidate.Frames <= mixed.Count - start
        && candidate.Left.SequenceEqual(CollectionsMarshal.AsSpan(mixed).Slice(start, candidate.Frames));

    /// <summary>
    /// Renders the mixer's cycles on the run's clock up to one cycle past now, as an output renders ahead of what it plays:
    /// the browser's pump calls it on each pass of the run's loop, so its streams and the warm-up are mixed as time passes.
    /// </summary>
    private void RenderToNow()
    {
        if (!MixerRuns)
        {
            return;
        }

        long now = FrameClock.Nanoseconds(_clock.GetTimestamp());
        long first = _firstMixed ??= now;
        while (first + (_mixed.Count * NanosecondsPerSecond / MixerCore.SampleRate) <= now + (Cycle * NanosecondsPerSecond / MixerCore.SampleRate))
        {
            RenderCycle(ServiceLookup.Get<MixerCore>(), first);
        }
    }

    private void RenderCycle(MixerCore mixer, long first)
    {
        var left = new float[Cycle];
        var right = new float[Cycle];
        mixer.RenderCycle(left, right, first + (_mixed.Count * NanosecondsPerSecond / MixerCore.SampleRate));
        _mixed.AddRange(left);
    }

    /// <summary>
    /// Renders the mixer's cycles on the run's clock on from what was rendered, as an output does, until no host sound and no
    /// warm-up hit is left to mix, and adds each whole known sound its mixed samples are, in order, with the moment its first
    /// frame played. Every sounding sample must belong to a known sound: Lead-in 50 is known whole, so the page's lead and
    /// the hit after its cue are heard as it exactly when they meet at their planned frames.
    /// </summary>
    private void Drain(MixerCore mixer)
    {
        HostSound[] known = [HostSound.Inviting];
        long first = _firstMixed ??= FrameClock.Nanoseconds(_clock.GetTimestamp());
        while (!mixer.HostSoundsPlayed)
        {
            if (_mixed.Count > MixerCore.SampleRate * DrainLimitSeconds)
            {
                throw new InvalidOperationException($"The mixer's host sounds were not all played within {DrainLimitSeconds} s of the run's clock.");
            }

            RenderCycle(mixer, first);
        }

        _heard.Clear();
        int offset = 0;
        int sounding;
        while ((sounding = CollectionsMarshal.AsSpan(_mixed)[offset..].IndexOfAnyExcept(0f)) >= 0)
        {
            int at = offset + sounding;
            HostSound sound = Array.Find(known, candidate => Matches(_mixed, candidate, at - candidate.Left.IndexOfAnyExcept(0f), offset))
                ?? throw new InvalidOperationException($"The mixer played sound from frame {at} that is not a known host sound.");
            int start = at - sound.Left.IndexOfAnyExcept(0f);
            _heard.Add(new Heard(sound, first + (start * NanosecondsPerSecond / MixerCore.SampleRate)));
            offset = start + sound.Frames;
        }
    }

    /// <summary>A host sound the mixer played, and the moment its first frame played.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Heard(HostSound Sound, long StartNanoseconds);

    /// <summary>Records the page speech's start and stop in the event log.</summary>
    private sealed class LoggedSpeech(List<string> events) : IPageSpeech
    {
        public string? ExtensionDirectory => null;

        public void Start(IApplicationSession application, TimeProvider clock) => events.Add("speech start");

        public void Shutdown() => events.Add("speech stop");
    }

    /// <summary>Records the mixer output's start and stop in the event log; a scripted failure fails the start.</summary>
    private sealed class LoggedOutput(FakeDesktopHost host) : IMixerOutput
    {
        public void Open(IMixerRender render, TimeProvider clock)
        {
            host.Events.Add("audio start");
            if (host.AudioFailure is { } failure)
            {
                throw failure;
            }
        }

        public void Close() => host.Events.Add("audio release");

        public void Dispose()
        {
            // The host owns the fake: the run stops it.
        }
    }
}
