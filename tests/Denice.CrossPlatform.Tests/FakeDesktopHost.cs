// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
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
    private readonly List<float> _mixedRight = [];
    private readonly InlineFrameRunner _frames;
    private readonly LoggedOutput _output;
    private readonly AnsweredEvidence[] _evidence;
    private long? _firstMixed;
    private int _skips;

    private FakeDesktopHost(TimeProvider clock, IRandomGenerator ids, string? withoutStep, string? unboundPart = null, bool degradedAudio = true)
    {
        _clock = clock;
        _evidence = [.. StatusStep.Parts.Select(part => new AnsweredEvidence(part, clock))];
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
            .Use(ids)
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
            .Shared<StartupOwner>(_ => new StartupOwner(StartupLimit ?? StartupOwner.Deadline))
            .Shared<IStartupOnline>(_ => new StartupOnline())
            .Use(Desktop)
            .Use(FrameSink)
            .Use(AudioSink);

        RegisterSteps(withoutStep, unboundPart, degradedAudio);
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
    /// Gets or sets the frames the output's device has accepted (<see cref="IMixerOutput.AcceptedFrames"/>): a test advances
    /// it where the device takes the mixer's output; the cycles the run renders add nothing to it.
    /// </summary>
    internal long AcceptedFrames { get; set; }

    /// <summary>
    /// Gets the frame on the mixer's clock just after the last one the fake output has rendered so far, or <see cref="long.MinValue"/>
    /// before any; with no injected skip, the mixer decided every frame before it.
    /// </summary>
    internal long RenderedThrough => _firstMixed is { } first ? MixerClock.Frame(first) + _mixed.Count : long.MinValue;

    /// <summary>
    /// Gets or sets how many frames the output skips once in each of the first <see cref="SkippedAttempts"/> started leads, when
    /// the lead's stream has reached <see cref="SkipAtLeadFrame"/>: frames the output never plays, which the stream never
    /// skips, as a Core Audio device whose sample counter jumps. Zero for none.
    /// </summary>
    internal int SkippedFrames { get; set; }

    /// <summary>Gets or sets the lead frame the stream has reached when the output skips.</summary>
    internal int SkipAtLeadFrame { get; set; }

    /// <summary>Gets or sets how many started leads the output skips during, one skip each.</summary>
    internal int SkippedAttempts { get; set; } = 1;

    /// <summary>
    /// Gets or sets a value indicating whether the output skips <see cref="SkippedFrames"/> once after the window first shows
    /// the online orb (the THUMP's jitter), whatever the leads did.
    /// </summary>
    internal bool SkipAfterThump { get; set; }

    /// <summary>Gets a value indicating whether the skip after the THUMP happened.</summary>
    internal bool SkippedAfterThump { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether the output's sample clock runs on while it supplies no cycle (MixerRuns off):
    /// on resuming, the cycles it missed are played as silence it never asked the mixer for, and its next cycle is stamped
    /// within one cycle of now, as a device whose sample clock kept counting through the gap. Off, it replays every missed
    /// cycle on its original frames, as an output whose sample clock paused.
    /// </summary>
    internal bool SkipsGaps { get; set; }

    /// <summary>
    /// Gets or sets the deadline the run's start owner is made with, before the run begins; null for production's 45 seconds.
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
    /// work, so the start's steps other than the browser's audio are proven; all but <paramref name="withheld"/>, if given,
    /// which is never reported, so its step is never proven.
    /// </summary>
    /// <param name="withheld">The one part not reported, or null for none.</param>
    internal static void ReportPartsUp(string? withheld = null)
    {
        foreach (string part in StatusStep.Parts.Where(part => !string.Equals(part, withheld, StringComparison.Ordinal)))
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
    internal static FakeDesktopHost Begin(TimeProvider clock) => Begin(clock, FixedGuidFactory.Create());

    /// <summary>Begins a test's fake host whose start plan leaves out one step, named, that production registers.</summary>
    /// <param name="clock">The run's clock, which the test keeps and advances.</param>
    /// <param name="withoutStep">The name of the start step left out.</param>
    /// <returns>The host.</returns>
    internal static FakeDesktopHost Begin(TimeProvider clock, string withoutStep)
    {
        var host = new FakeDesktopHost(clock, FixedGuidFactory.Create(), withoutStep);
        host.Script.ClosesAfterPumps = 1;
        return host;
    }

    /// <summary>Begins a test's fake host whose identities come from <paramref name="ids"/>, not the fixed one.</summary>
    /// <param name="clock">The run's clock, which the test keeps and advances.</param>
    /// <param name="ids">The run's identities.</param>
    /// <returns>The host.</returns>
    internal static FakeDesktopHost Begin(TimeProvider clock, IRandomGenerator ids)
    {
        var host = new FakeDesktopHost(clock, ids, withoutStep: null);
        host.Script.ClosesAfterPumps = 1;
        return host;
    }

    /// <summary>
    /// Begins a test's fake host whose registration, unlike production's, permits no step to start degraded: every step,
    /// the browser audio step too, is mandatory, and the deadline cancels the attempt.
    /// </summary>
    /// <param name="clock">The run's clock, which the test keeps and advances.</param>
    /// <param name="ids">The run's identities; the fixed one unless given.</param>
    /// <returns>The host.</returns>
    internal static FakeDesktopHost BeginStrict(TimeProvider clock, IRandomGenerator? ids = null)
    {
        var host = new FakeDesktopHost(clock, ids ?? FixedGuidFactory.Create(), withoutStep: null, degradedAudio: false);
        host.Script.ClosesAfterPumps = 1;
        return host;
    }

    /// <summary>Begins a test's fake host whose start plan has a status part's step with no evidence source.</summary>
    /// <param name="clock">The run's clock, which the test keeps and advances.</param>
    /// <param name="part">The status part whose step is left unbound.</param>
    /// <returns>The host.</returns>
    internal static FakeDesktopHost BeginUnbound(TimeProvider clock, string part)
    {
        var host = new FakeDesktopHost(clock, FixedGuidFactory.Create(), withoutStep: null, part);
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
    /// Renders the mixer on, as <see cref="SilentFrom"/> does, until the mix holds a span of the mixer's own frames, and copies
    /// both channels over it. The mixer numbers its frames on the host clock (<see cref="MixerClock.Frame"/>): its first cycle
    /// starts at the first mixed frame's moment, and each sample rendered after it is the next frame, while no skip is injected.
    /// </summary>
    /// <param name="from">The span's first frame, on the mixer's clock.</param>
    /// <param name="frames">How many frames the span holds.</param>
    /// <returns>How many frames after the first mixed frame the span starts, and both channels' samples over it.</returns>
    internal MixedSpan MixedOver(long from, int frames)
    {
        if (SkippedFrames > 0 || SkipAfterThump)
        {
            throw new InvalidOperationException("An injected skip parts the mixer's frames from the mix's samples.");
        }

        MixerCore mixer = ServiceLookup.Get<MixerCore>();
        long first = _firstMixed ??= FrameClock.Nanoseconds(_clock.GetTimestamp());
        long offset = from - MixerClock.Frame(first);
        if (offset < 0 || frames <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(from), $"The span from frame {from} for {frames} frames does not lie after the first mixed frame, {MixerClock.Frame(first)}.");
        }

        while (_mixed.Count < offset + frames)
        {
            if (_mixed.Count > MixerCore.SampleRate * DrainLimitSeconds)
            {
                throw new InvalidOperationException($"The mix did not reach frame {from + frames} within {DrainLimitSeconds} s of the run's clock.");
            }

            RenderCycle(mixer, first);
        }

        return new MixedSpan(offset, CollectionsMarshal.AsSpan(_mixed).Slice((int)offset, frames).ToArray(), CollectionsMarshal.AsSpan(_mixedRight).Slice((int)offset, frames).ToArray());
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
        foreach (AnsweredEvidence evidence in _evidence)
        {
            evidence.Answer();
        }

        if (!MixerRuns)
        {
            return;
        }

        long now = FrameClock.Nanoseconds(_clock.GetTimestamp());
        long first = _firstMixed ??= now;
        if (SkipsGaps)
        {
            long missed = (now - (first + (_mixed.Count * NanosecondsPerSecond / MixerCore.SampleRate))) * MixerCore.SampleRate / NanosecondsPerSecond / Cycle * Cycle;
            if (missed > 0)
            {
                _mixed.AddRange(new float[missed]);
                _mixedRight.AddRange(new float[missed]);
            }
        }

        while (first + (_mixed.Count * NanosecondsPerSecond / MixerCore.SampleRate) <= now + (Cycle * NanosecondsPerSecond / MixerCore.SampleRate))
        {
            if (SkippedFrames > 0 && _skips < SkippedAttempts && LeadPage.Starts > _skips && LeadPage.LatestPlayed >= SkipAtLeadFrame)
            {
                _skips++;
                _mixed.AddRange(new float[SkippedFrames]);
                _mixedRight.AddRange(new float[SkippedFrames]);
            }

            if (SkipAfterThump && !SkippedAfterThump && Window.Presented.Exists(static presented => presented.Look.Jitter != 0))
            {
                SkippedAfterThump = true;
                _mixed.AddRange(new float[SkippedFrames]);
                _mixedRight.AddRange(new float[SkippedFrames]);
            }

            RenderCycle(ServiceLookup.Get<MixerCore>(), first);
        }
    }

    private void RenderCycle(MixerCore mixer, long first)
    {
        var left = new float[Cycle];
        var right = new float[Cycle];
        mixer.RenderCycle(left, right, first + (_mixed.Count * NanosecondsPerSecond / MixerCore.SampleRate));
        _mixed.AddRange(left);
        _mixedRight.AddRange(right);
    }

    // The start's steps, as production registers them, each status part bound to its evidence source, but for one a test
    // leaves out or leaves unbound, with production's permission for the browser audio step to start degraded unless a test
    // leaves it out.
    private void RegisterSteps(string? withoutStep, string? unboundPart, bool degradedAudio)
    {
        IStartupStep[] steps =
        [
            .. _evidence.Select(evidence => new StatusStep(evidence.Part, string.Equals(evidence.Part, unboundPart, StringComparison.Ordinal) ? null : evidence)),
            new BrowserAudioStep(),
            new MixerOutputStep(),
        ];
        foreach (IStartupStep step in steps.Where(step => !string.Equals(step.Name, withoutStep, StringComparison.Ordinal)))
        {
            _ = _layer.Add(step);
        }

        if (degradedAudio)
        {
            _ = _layer.Add(new StartupCoordinator.DegradedPermission(typeof(BrowserAudioStep), [.. BrowserAudioStep.LossDescriptions]));
        }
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

    /// <summary>A span of the mix: where it starts, in frames after the first mixed frame, and both channels' samples over it.</summary>
    /// <param name="Offset">How many frames after the first mixed frame the span starts.</param>
    /// <param name="Left">The left channel's samples.</param>
    /// <param name="Right">The right channel's samples.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct MixedSpan(long Offset, float[] Left, float[] Right);

    /// <summary>A host sound the mixer played, and the moment its first frame played.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Heard(HostSound Sound, long StartNanoseconds);

    /// <summary>
    /// A status part's evidence source as the real ones behave: a request for fresh evidence is answered by an observation
    /// made after it, on a later pump once the run's clock has passed the request, and only while the part is Up then.
    /// Reading <see cref="Current"/> never makes evidence, so an Up from before the request proves nothing new.
    /// </summary>
    private sealed class AnsweredEvidence(string part, TimeProvider clock) : IStatusEvidence
    {
        private readonly Lock _gate = new();
        private long _wanted = long.MaxValue;
        private StatusIdentity? _answer;
        private long _answers;

        public string Part => part;

        public StatusIdentity? Current
        {
            get
            {
                lock (_gate)
                {
                    return _answer;
                }
            }
        }

        public void WantFresh(long after)
        {
            lock (_gate)
            {
                _wanted = after;
            }
        }

        public string Describe(StatusIdentity identity) => string.Create(CultureInfo.InvariantCulture, $"{part} observation {identity.Generation}");

        // One pump's observation: answers the open request once the clock has passed it, if the part is Up now.
        internal void Answer()
        {
            long now = clock.GetTimestamp();
            MachineFact<PartState> state = ServiceLookup.Get<IStatus>().Read(part);
            lock (_gate)
            {
                if (now <= _wanted || state.State != MachineFactState.Known || state.Value != PartState.Up)
                {
                    return;
                }

                _answer = new StatusIdentity(1, ++_answers, now);
                _wanted = long.MaxValue;
            }
        }
    }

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
        public long AcceptedFrames => host.AcceptedFrames;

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
