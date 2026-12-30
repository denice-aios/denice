// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>A mixer whose every source's leave fails; everything else is the real mixer's.</summary>
/// <param name="real">The real mixer.</param>
internal sealed class LeaveFailingMixer(IMixer real) : IMixer
{
    internal const string Failure = "the mixer could not take the stream out";

    public CallbackFailures Failures => real.Failures;

    public long Cycles => real.Cycles;

    public Action? MainThreadTick
    {
        get => real.MainThreadTick;
        set => real.MainThreadTick = value;
    }

    public long SpeechFramesQueued => real.SpeechFramesQueued;

    public long SpeechFramesDone => real.SpeechFramesDone;

    public IMixerClaim Register(IMixerSource source) => real.Register(source);

    public void Unregister(IMixerSource source) => throw new RedirectionException(Failure);

    public bool RecordFailure(CallbackSite site, Exception failure) => real.RecordFailure(site, failure);

    public void QueueSpeech(float[] samples) => real.QueueSpeech(samples);

    public void HoldSpeech(bool held) => real.HoldSpeech(held);

    public void ClearSpeech() => real.ClearSpeech();

    public void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds) => real.RenderCycle(left, right, hostNanoseconds);

    public void RenderCycle(Span<float> left, Span<float> right, long hostNanoseconds, long captureNanoseconds, long silentThroughNanoseconds, long? placementNanoseconds = null) =>
        real.RenderCycle(left, right, hostNanoseconds, captureNanoseconds, silentThroughNanoseconds, placementNanoseconds);
}
