// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The mixer side of libcef.dll's redirected audio (<see cref="ICefAudioImports.Redirect"/>): the mixer's rate, the clients
/// and page speech it mixes, the failures it records and the audio trace. Chromium's calls arrive on its own threads,
/// concurrently; no member may block except <see cref="WriteSpeech"/>.
/// </summary>
public interface ICefAudioSink
{
    /// <summary>Gets the mixer's rate in Hz: the rate of every format the redirection reports.</summary>
    int SampleRate { get; }

    /// <summary>Gets a value indicating whether the audio trace observes anything; when it does not, nothing is formatted for it.</summary>
    bool IsTracing { get; }

    /// <summary>Makes the client for one render-client activation (<c>IMMDevice::Activate(IAudioClient)</c>).</summary>
    /// <param name="device">The endpoint id Chromium activated.</param>
    /// <returns>The client; Chromium's COM reference owns the object that holds it.</returns>
    IRedirectedRenderClient OpenRenderClient(string device);

    /// <summary>
    /// Queues page speech (16-bit mono at <see cref="SampleRate"/>) and returns once all but one mixer period of what is
    /// queued has played.
    /// </summary>
    /// <param name="samples">The samples, valid only for the call.</param>
    void WriteSpeech(ReadOnlySpan<short> samples);

    /// <summary>Records a condition the redirection does not carry (the audio would play outside the mix), without throwing.</summary>
    /// <param name="message">What is not carried and why.</param>
    void Refuse(string message);

    /// <summary>Records a failure caught at a redirection callback, for the main thread.</summary>
    /// <param name="failure">The failure.</param>
    /// <returns>Whether it was recorded; <see langword="false"/> for a fatal failure, which is then let through.</returns>
    bool Record(Exception failure);

    /// <summary>Adds one line to the audio trace.</summary>
    /// <param name="text">The line.</param>
    void Note(string text);

    /// <summary>Adds to a trace counter.</summary>
    /// <param name="counter">The counter's name.</param>
    /// <param name="amount">The amount.</param>
    void Count(string counter, long amount);
}
