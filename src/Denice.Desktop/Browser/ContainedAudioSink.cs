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
    public void OnAudioStarted(int channels, int sampleRate) => _state.Contain(() => ServiceLookup.Get<IPlatformBrowserAudioSink>().OnAudioStarted(channels, sampleRate));

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts)
    {
        // The samples are borrowed for this call only, so they are copied before the contained call.
        float[] samples = planarSamples.ToArray();
        _state.Contain(() => ServiceLookup.Get<IPlatformBrowserAudioSink>().OnAudioPacket(samples, frames, pts));
    }

    /// <inheritdoc />
    public void OnAudioSilentThrough(long pts) => _state.Contain(() => ServiceLookup.Get<IPlatformBrowserAudioSink>().OnAudioSilentThrough(pts));

    /// <inheritdoc />
    public void OnAudioStopped() => _state.Contain(() => ServiceLookup.Get<IPlatformBrowserAudioSink>().OnAudioStopped());

    /// <inheritdoc />
    public void OnAudioError(string message) => _state.Contain(() => ServiceLookup.Get<IPlatformBrowserAudioSink>().OnAudioError(message));
}
