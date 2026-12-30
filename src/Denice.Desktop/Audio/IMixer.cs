// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;

namespace Denice.Desktop.Audio;

/// <summary>
/// The process's one browser mixer as each OS's audio code uses it: its redirected streams join and leave it, page speech
/// is queued into it, and the OS's mixer output renders its cycles.
/// </summary>
public interface IMixer : IMixerRender
{
    /// <summary>The mixer's sample rate.</summary>
    const int SampleRate = 48000;

    /// <summary>The most frames one cycle mixes; a longer cycle is cleared beyond this and left silent there.</summary>
    const int MaximumCycleFrames = 4096;

    /// <summary>Gets the number of completed render cycles.</summary>
    long Cycles { get; }

    /// <summary>Gets or sets the work run on the main thread each time mixed audio is drained (speech events).</summary>
    Action? MainThreadTick { get; set; }

    /// <summary>Gets every speech frame ever queued; an utterance's position starts here.</summary>
    long SpeechFramesQueued { get; }

    /// <summary>Gets every queued speech frame that has been mixed or discarded.</summary>
    long SpeechFramesDone { get; }

    /// <summary>
    /// Adds a source to the snapshot the render thread reads; registering a registered source changes nothing. The source is
    /// found again by reference, so the same source must be passed to <see cref="Unregister"/>.
    /// </summary>
    /// <param name="source">The source: an OS's stream, which mixes itself.</param>
    /// <returns>The source's registration.</returns>
    IMixerClaim Register(IMixerSource source);

    /// <summary>
    /// Takes the source out of the mix and returns only when the render thread is not inside its mix call and can never
    /// enter it again. The browser frees what the call reads once its own stop returns, so there is no timeout: the wait
    /// lasts exactly as long as the source's own running call. Waiting longer than two seconds is reported while the wait
    /// continues.
    /// </summary>
    /// <param name="source">The source, the same one passed to <see cref="Register"/>; one that is not registered changes nothing.</param>
    void Unregister(IMixerSource source);

    /// <summary>Records a failure at one of the mixer's callback sites on the mixer's own recorder, for the main thread.</summary>
    /// <param name="site">The callback site.</param>
    /// <param name="failure">The exception.</param>
    /// <returns><see langword="false"/> for a fatal runtime failure, which is not recorded; otherwise <see langword="true"/>.</returns>
    bool RecordFailure(CallbackSite site, Exception failure);

    /// <summary>Queues speech already converted to the mixer rate, as one mono block.</summary>
    /// <param name="samples">The 48 kHz mono samples.</param>
    void QueueSpeech(float[] samples);

    /// <summary>Holds speech at the next buffer boundary, or resumes it.</summary>
    /// <param name="held">Whether speech is held.</param>
    void HoldSpeech(bool held);

    /// <summary>Discards speech that has not been mixed yet, including the rest of the block being mixed.</summary>
    void ClearSpeech();

    /// <summary>Renders a cycle whose capture timestamp is provided by the output's sample clock.</summary>
    /// <param name="left">The left channel to fill.</param>
    /// <param name="right">The right channel to fill.</param>
    /// <param name="hostNanoseconds">The host timestamp used by the mixer to schedule sound.</param>
    /// <param name="captureNanoseconds">The position of the first mixed sample on the capture timeline.</param>
    /// <param name="silentThroughNanoseconds">The latest capture time known to be silent if the cycle has no source.</param>
    /// <param name="placementNanoseconds">
    /// The cycle's first frame on the output's own sample sequence, which places the warm-up's lead and cue and decides when
    /// a cycle is placed again; <see langword="null"/> places on <paramref name="captureNanoseconds"/>.
    /// </param>
    void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds, long captureNanoseconds, long silentThroughNanoseconds, long? placementNanoseconds = null);
}
