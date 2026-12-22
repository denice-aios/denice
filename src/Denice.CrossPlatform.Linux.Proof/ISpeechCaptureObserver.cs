// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Proof;

/// <summary>
/// What times the speech capture's sounding bursts (the proof's speech burst tracker): it sees each queued block where it
/// arrives from the capture, and each mixer cycle that takes from it. Neither member may block or allocate: the second runs
/// on the mixer's real-time thread.
/// </summary>
internal interface ISpeechCaptureObserver
{
    /// <summary>The capture queued a block for the mixer.</summary>
    /// <param name="samples">The block's samples.</param>
    /// <param name="queuedFrom">The queue position of its first frame.</param>
    /// <param name="pendingBefore">The frames queued before it.</param>
    /// <param name="overflows">The queue's overflow frames so far.</param>
    /// <param name="hostNanoseconds">The host time it was queued at.</param>
    void OnCaptured(ReadOnlySpan<float> samples, long queuedFrom, long pendingBefore, long overflows, long hostNanoseconds);

    /// <summary>The mixer took from the capture.</summary>
    /// <param name="mixedFrames">The frames mixed so far.</param>
    /// <param name="hostNanoseconds">The cycle's host time.</param>
    [AllocationFree]
    void OnMixed(long mixedFrames, long hostNanoseconds);
}
