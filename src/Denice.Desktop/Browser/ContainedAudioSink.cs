// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// The browser's audio sink as a CEF audio handler calls it from CEF's threads: every call is contained at the native
/// boundary, its failure kept in the <see cref="BrowserState"/> for the main loop.
/// </summary>
internal sealed class ContainedAudioSink : IPlatformBrowserAudioSink
{
    private readonly BrowserState _state;
    private readonly IPlatformBrowserAudioSink _sink;

    private ContainedAudioSink(BrowserState state, IPlatformBrowserAudioSink sink)
    {
        _state = state;
        _sink = sink;
    }

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => _state.Contain(() => _sink.OnAudioStarted(channels, sampleRate));

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts)
    {
        // The samples are borrowed for this call only, so they are copied before the contained call.
        float[] samples = planarSamples.ToArray();
        _state.Contain(() => _sink.OnAudioPacket(samples, frames, pts));
    }

    /// <inheritdoc />
    public void OnAudioSilentThrough(long pts) => _state.Contain(() => _sink.OnAudioSilentThrough(pts));

    /// <inheritdoc />
    public void OnAudioStopped() => _state.Contain(_sink.OnAudioStopped);

    /// <inheritdoc />
    public void OnAudioError(string message) => _state.Contain(() => _sink.OnAudioError(message));

    /// <summary>Creates the contained sink.</summary>
    /// <param name="state">The browser state that keeps a contained failure.</param>
    /// <param name="sink">The browser's audio sink.</param>
    /// <returns>The contained sink.</returns>
    internal static IPlatformBrowserAudioSink Create(BrowserState state, IPlatformBrowserAudioSink sink)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(sink);
        return new ContainedAudioSink(state, sink);
    }
}
