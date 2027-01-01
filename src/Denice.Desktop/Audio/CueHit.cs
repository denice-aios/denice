// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Startup;

namespace Denice.Desktop.Audio;

/// <summary>
/// The cue's hit, Lead-in 50 from its cue on, held out of the mixer's buffer until the start's final boundary decides
/// (#335). In the cycle that holds the hit's first frame the
/// boundary is asked: when it commits, the hit plays from that frame to its end; when it waits for a late turn of the final
/// animation, each later cycle asks again with nothing played, and a commit there plays the whole hit from that cycle's first
/// frame; otherwise, or when no cycle reached that frame in time, the hit is cancelled and never enters the buffer. Once released it plays exactly once, in output
/// order to its last frame, whatever the cycles' host stamps do afterwards: one THUMP ("It cannot rewrite the startup event
/// or play a second THUMP."). Render thread only after construction; no locks and no allocation.
/// </summary>
internal sealed class CueHit
{
    private readonly HostSound _hit;
    private readonly long _startFrame;
    private readonly StartupCoordinator.Boundary _boundary;
    private int _state;

    // The frame the hit's first frame plays at: the scheduled one, or for a late turn the first frame of the cycle that
    // committed it. Render thread only.
    private long _fromFrame;

    // The hit's frames mixed so far, in output order: written by the render thread only, read by Done from any thread.
    private long _played;

    /// <summary>Initializes a new instance of the <see cref="CueHit"/> class: armed, undecided.</summary>
    /// <param name="hit">The hit, the sound from its cue on.</param>
    /// <param name="startFrame">The frame of the mixer's clock its first frame plays at, the boundary's moment.</param>
    /// <param name="boundary">The start's final boundary for this attempt.</param>
    internal CueHit(HostSound hit, long startFrame, StartupCoordinator.Boundary boundary)
    {
        ArgumentNullException.ThrowIfNull(hit);
        ArgumentNullException.ThrowIfNull(boundary);
        _hit = hit;
        _startFrame = startFrame;
        _fromFrame = startFrame;
        _boundary = boundary;
    }

    /// <summary>Where the hit stands.</summary>
    internal enum HitState
    {
        /// <summary>Its frame has not been reached.</summary>
        Armed,

        /// <summary>The boundary committed: it plays.</summary>
        Released,

        /// <summary>The boundary did not commit: it never plays.</summary>
        Cancelled,
    }

    /// <summary>Gets where the hit stands, from any thread.</summary>
    internal HitState State => (HitState)Volatile.Read(ref _state);

    /// <summary>Gets a value indicating whether the hit is over: withheld, or released and mixed to its last frame.</summary>
    internal bool Done => State == HitState.Cancelled || (State == HitState.Released && Volatile.Read(ref _played) >= _hit.Frames);

    /// <summary>Adds the hit's frames in this cycle, once released; decides it in the cycle that holds its first frame.</summary>
    /// <param name="left">The mix's left channel for the cycle.</param>
    /// <param name="right">The mix's right channel for the cycle.</param>
    /// <param name="cycleFrame">The cycle's first frame on the mixer's clock.</param>
    internal void MixInto(Span<float> left, Span<float> right, long cycleFrame)
    {
        int frames = Math.Min(left.Length, right.Length);
        long cycleEnd = cycleFrame + frames;
        HitState state = State;
        if (state == HitState.Armed)
        {
            if (cycleEnd <= _startFrame)
            {
                return;
            }

            // Decided by the cycle that holds the hit's first frame; the hit plays only if it committed. A decision that lacks
            // only the final animation's turn on screen waits for it: each later cycle asks again, nothing is played meanwhile,
            // and a late commit plays the whole hit from that cycle's first frame, once.
            _ = _boundary.TryCommit(MixerClock.Nanoseconds(cycleFrame), MixerClock.Nanoseconds(cycleEnd));
            if (_boundary.WaitingForTurn)
            {
                return;
            }

            bool late = _boundary.CommittedLate;
            state = _boundary.IsCommitted && (late || cycleFrame <= _startFrame) ? HitState.Released : HitState.Cancelled;
            if (late)
            {
                _fromFrame = cycleFrame;
            }

            Volatile.Write(ref _state, (int)state);
        }

        if (state != HitState.Released)
        {
            return;
        }

        // The onset is placed on the mixer's clock once, in the cycle that released the hit, which holds its first frame. From
        // then on each cycle continues where the last one ended, so a cycle stamped back or ahead of the sequence can neither
        // play a frame again nor skip one.
        long played = _played;
        int first = played == 0 ? (int)Math.Max(0, _fromFrame - cycleFrame) : 0;
        int take = (int)Math.Min(frames - first, _hit.Frames - played);
        if (take <= 0)
        {
            return;
        }

        Volatile.Write(ref _played, played + take);
        ReadOnlySpan<float> hitLeft = _hit.Left.Slice((int)played, take);
        ReadOnlySpan<float> hitRight = _hit.Right.Slice((int)played, take);
        for (int index = 0; index < take; index++)
        {
            left[first + index] += hitLeft[index];
            right[first + index] += hitRight[index];
        }
    }
}
