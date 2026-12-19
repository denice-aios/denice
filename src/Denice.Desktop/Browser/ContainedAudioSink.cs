// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The registered browser audio sink as a CEF audio handler calls it from CEF's threads: every call is contained at the
/// native boundary, its failure kept in the <see cref="BrowserState"/> for the main loop.
/// </summary>
internal sealed class ContainedAudioSink : IPlatformBrowserAudioSink
{
    private readonly BrowserState _state;

    /// <summary>
    /// Initializes a new instance of the <see cref="ContainedAudioSink"/> class. Made only in the assembly's Register
    /// method, through the <see cref="ContainedAudioSinkMaker"/>.
    /// </summary>
    /// <param name="state">The browser state that keeps a contained failure.</param>
    internal ContainedAudioSink(BrowserState state) => _state = state ?? throw new ArgumentNullException(nameof(state));

    // Which sink call an AudioCall makes.
    private enum AudioEvent
    {
        Started,
        Packet,
        SilentThrough,
        Stopped,
        Error,
    }

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => _state.Contain(new AudioCall(AudioEvent.Started, [], channels, sampleRate, 0, null));

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts) =>
        _state.Contain(new AudioCall(AudioEvent.Packet, planarSamples, frames, 0, pts, null));

    /// <inheritdoc />
    public void OnAudioSilentThrough(long pts) => _state.Contain(new AudioCall(AudioEvent.SilentThrough, [], 0, 0, pts, null));

    /// <inheritdoc />
    public void OnAudioStopped() => _state.Contain(new AudioCall(AudioEvent.Stopped, [], 0, 0, 0, null));

    /// <inheritdoc />
    public void OnAudioError(string message) => _state.Contain(new AudioCall(AudioEvent.Error, [], 0, 0, 0, message));

    // One sink call with its arguments: the packet's samples are the callback's own, borrowed for this call, and are passed
    // on within it, so they need no copy.
    private readonly ref struct AudioCall(AudioEvent what, ReadOnlySpan<float> samples, int first, int second, long pts, string? message) : IContainedCall
    {
        private readonly ReadOnlySpan<float> _samples = samples;

        public void Run()
        {
            IPlatformBrowserAudioSink sink = ServiceLookup.Get<IPlatformBrowserAudioSink>();
            switch (what)
            {
                case AudioEvent.Started:
                    sink.OnAudioStarted(first, second);
                    break;
                case AudioEvent.Packet:
                    sink.OnAudioPacket(_samples, first, pts);
                    break;
                case AudioEvent.SilentThrough:
                    sink.OnAudioSilentThrough(pts);
                    break;
                case AudioEvent.Stopped:
                    sink.OnAudioStopped();
                    break;
                default:
                    sink.OnAudioError(message!);
                    break;
            }
        }
    }
}
