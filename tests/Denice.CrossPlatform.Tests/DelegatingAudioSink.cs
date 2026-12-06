// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The shared test browser audio sink: it hands each call to the test's handlers (a fixture that records the stream passes
/// its own), or discards everything (<see cref="Silent"/>) for a fixture whose browser keeps page audio itself.
/// </summary>
internal sealed class DelegatingAudioSink : IPlatformBrowserAudioSink
{
    private readonly Action<int, int> started;
    private readonly Action<ReadOnlySpan<float>, int, long> packet;
    private readonly Action stopped;
    private readonly Action<string> error;
    private readonly Action<long> silentThrough;

    private DelegatingAudioSink(Action<int, int> started, Action<ReadOnlySpan<float>, int, long> packet, Action stopped, Action<string> error, Action<long> silentThrough)
    {
        this.silentThrough = silentThrough;
        this.started = started;
        this.packet = packet;
        this.stopped = stopped;
        this.error = error;
    }

    /// <summary>Creates a sink that discards every call.</summary>
    /// <returns>The audio sink.</returns>
    public static IPlatformBrowserAudioSink Silent() => new DelegatingAudioSink((_, _) => { }, (_, _, _) => { }, () => { }, _ => { }, _ => { });

    /// <summary>Creates a sink that hands each call to a handler.</summary>
    /// <param name="started">The handler of the stream format: channels and sample rate.</param>
    /// <param name="packet">The handler of each packet: the planar samples (channel by channel), the frames and the CEF timestamp in milliseconds.</param>
    /// <param name="stopped">The handler of the stream's end.</param>
    /// <param name="error">The handler of a capture failure.</param>
    /// <param name="silentThrough">The handler of the end of the mixer's silence (CEF timestamp in milliseconds); none ignores it.</param>
    /// <returns>The audio sink.</returns>
    public static IPlatformBrowserAudioSink Create(Action<int, int> started, Action<ReadOnlySpan<float>, int, long> packet, Action stopped, Action<string> error, Action<long>? silentThrough = null) => new DelegatingAudioSink(
        started ?? throw new ArgumentNullException(nameof(started)),
        packet ?? throw new ArgumentNullException(nameof(packet)),
        stopped ?? throw new ArgumentNullException(nameof(stopped)),
        error ?? throw new ArgumentNullException(nameof(error)),
        silentThrough ?? (_ => { }));

    /// <inheritdoc />
    public void OnAudioStarted(int channels, int sampleRate) => started(channels, sampleRate);

    /// <inheritdoc />
    public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts) => packet(planarSamples, frames, pts);

    /// <inheritdoc />
    public void OnAudioSilentThrough(long pts) => silentThrough(pts);

    /// <inheritdoc />
    public void OnAudioStopped() => stopped();

    /// <inheritdoc />
    public void OnAudioError(string message) => error(message);
}
