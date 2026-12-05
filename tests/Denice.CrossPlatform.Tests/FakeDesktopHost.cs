// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An OS with no OS for the one desktop run: a test layer, begun by the test that makes it, holding a scripted browser, a
/// fake window, a fake encoder, an inline frame runner, a logged mixer output and page speech, its own mixer, and a fresh
/// desktop run, so the run under test gets every OS part from the lookup as it does in production. Every call the run makes
/// on them is written to one ordered event log, so the run's start and stop order is asserted on every OS. Any other
/// service the run asks for fails by name. Disposing it ends the layer.
/// </summary>
internal sealed class FakeDesktopHost : IDisposable
{
    private readonly TestLayer _layer;
    private readonly List<HostSound> _heard = [];

    private FakeDesktopHost(TimeProvider clock)
    {
        Script.Events = Events;
        Encoder.Events = Events;
        Window = new FakeDesktopWindow(Events);
        _layer = TestLookup.Begin(Unfaked.Fail)
            .Use(clock)
            .Use<IDesktopWindow>(Window)
            .Use<IVideoEncoder>(Encoder)
            .Use<IFrameRunner>(new InlineFrameRunner())
            .Use(Script.Browser())
            .Use<IPageSpeech>(new LoggedSpeech(Events))
            .Use<IMixerOutput>(new LoggedOutput(this))
            .Shared(_ => new MixerCore())
            .Shared(_ => new BrowserMixer())
            .Use(Desktop)
            .Use<IPlatformDesktop>(Desktop)
            .Use<IPlatformBrowserFrameSink>(Desktop)
            .Use<IPlatformBrowserAudioSink>(Desktop);
    }

    /// <summary>Gets the desktop run under test, fresh for this test.</summary>
    internal DesktopRun Desktop { get; } = new();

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

    /// <inheritdoc />
    public void Dispose()
    {
        _layer.Dispose();
        Encoder.Release();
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
