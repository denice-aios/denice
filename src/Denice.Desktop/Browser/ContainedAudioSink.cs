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

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => _state.Contain(() =>
    {
        // Got here, off the per-packet calls, so they reach the sink with ServiceLookup.Remembered and never build it.
        ServiceLookup.Get<IPlatformBrowserAudioSink>().OnAudioStarted(channels, sampleRate);
    });

    /// <inheritdoc />
    [AllocationFree]
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts) => _state.Contain(new PacketCall(planarSamples, frames, pts));

    /// <inheritdoc />
    [AllocationFree]
    public void OnAudioSilentThrough(long pts) => _state.Contain(new SilenceCall(pts));

    /// <inheritdoc />
    public void OnAudioStopped() => _state.Contain(() => ServiceLookup.Get<IPlatformBrowserAudioSink>().OnAudioStopped());

    /// <inheritdoc />
    public void OnAudioError(string message) => _state.Contain(() => ServiceLookup.Get<IPlatformBrowserAudioSink>().OnAudioError(message));

    // One packet: its samples are the callback's own, borrowed for this call, and are passed on within it, so they need no copy.
    private readonly ref struct PacketCall(ReadOnlySpan<float> samples, int frames, long pts) : IContainedCall
    {
        private readonly ReadOnlySpan<float> _samples = samples;

        [AllocationFree]
        public void Run() => ServiceLookup.Remembered<IPlatformBrowserAudioSink>().OnAudioPacket(_samples, frames, pts);
    }

    // The end of the mixer's silence.
    private readonly struct SilenceCall(long pts) : IContainedCall
    {
        [AllocationFree]
        public void Run() => ServiceLookup.Remembered<IPlatformBrowserAudioSink>().OnAudioSilentThrough(pts);
    }
}
