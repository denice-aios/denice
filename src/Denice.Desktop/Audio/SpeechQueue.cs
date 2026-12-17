// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;

namespace Denice.Desktop.Audio;

/// <summary>
/// Page speech waiting to be mixed. Any thread queues and clears blocks; only the render thread takes them off the queue
/// and mixes them. Positions are counted in mixer frames: <see cref="Queued"/> only grows, each block keeps the position it
/// was queued at, and <see cref="Done"/> is the position up to which speech was either mixed or discarded by a clear, so an
/// utterance queued at <c>Queued</c> = q is fully played exactly when <c>Done</c> reaches q plus its length, whether or not
/// earlier speech was cancelled. A clear takes nothing off the queue itself (issue #227: a clear that did raced the render
/// thread's own take, which then mixed a later block out of order); it records the queued position as its mark, and the
/// render thread drops every block queued before the mark when it next reaches one.
/// </summary>
internal sealed class SpeechQueue
{
    private readonly ConcurrentQueue<QueuedBlock> _blocks = new();
    private QueuedBlock _current;
    private int _offset;
    private long _queued;
    private long _played;
    private long _clearedTo;
    private long _mixed;
    private volatile bool _held;

    /// <summary>Gets every frame ever queued.</summary>
    internal long Queued => Interlocked.Read(ref _queued);

    /// <summary>Gets the position up to which queued speech has been mixed or discarded.</summary>
    internal long Done => Math.Max(Interlocked.Read(ref _played), Interlocked.Read(ref _clearedTo));

    /// <summary>Gets every frame mixed into the output.</summary>
    internal long Mixed => Interlocked.Read(ref _mixed);

    /// <summary>Queues one mono block at the mixer rate.</summary>
    /// <param name="samples">The samples.</param>
    internal void Enqueue(float[] samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        long start = Interlocked.Add(ref _queued, samples.Length) - samples.Length;
        _blocks.Enqueue(new QueuedBlock(samples, start));
    }

    /// <summary>
    /// Discards every frame queued so far: <see cref="Done"/> moves to <see cref="Queued"/> at once, and the render thread
    /// drops the blocks before that mark, the rest of the block it is mixing included, on its next mix.
    /// </summary>
    internal void Clear()
    {
        long mark = Queued;
        long seen = Interlocked.Read(ref _clearedTo);
        while (mark > seen)
        {
            long found = Interlocked.CompareExchange(ref _clearedTo, mark, seen);
            if (found == seen)
            {
                return;
            }

            seen = found;
        }
    }

    /// <summary>Holds speech at the next block boundary, or resumes it.</summary>
    /// <param name="held">Whether speech is held.</param>
    internal void Hold(bool held) => _held = held;

    /// <summary>Adds queued speech to both channels; render thread only, no locks or allocation.</summary>
    /// <param name="left">The left channel to add to.</param>
    /// <param name="right">The right channel to add to.</param>
    /// <returns>The frames of speech mixed in this call.</returns>
    internal int MixInto(Span<float> left, Span<float> right)
    {
        if (_current.Samples is not null && Cleared(_current))
        {
            _current = default;
        }

        int frames = Math.Min(left.Length, right.Length);
        int frame = 0;
        while (frame < frames)
        {
            if ((_current.Samples is null || _offset >= _current.Samples.Length) && !TakeNext())
            {
                return frame;
            }

            float[] samples = _current.Samples!;
            int take = Math.Min(frames - frame, samples.Length - _offset);
            for (int index = 0; index < take; index++)
            {
                float sample = samples[_offset + index];
                left[frame + index] += sample;
                right[frame + index] += sample;
            }

            _offset += take;
            frame += take;
            Interlocked.Add(ref _mixed, take);
            Interlocked.Exchange(ref _played, _current.Start + _offset);
        }

        return frame;
    }

    private bool Cleared(QueuedBlock block) => block.Start < Interlocked.Read(ref _clearedTo);

    // Takes the next block that no clear has discarded, unless speech is held; dropped blocks were counted done by the
    // clear's mark.
    private bool TakeNext()
    {
        while (!_held && _blocks.TryDequeue(out QueuedBlock next))
        {
            if (!Cleared(next))
            {
                _current = next;
                _offset = 0;
                return true;
            }
        }

        _current = default;
        return false;
    }

    /// <summary>One queued block and the position it was queued at.</summary>
    /// <param name="Samples">The block's mono samples.</param>
    /// <param name="Start">The position of its first frame among every frame ever queued.</param>
    private readonly record struct QueuedBlock(float[]? Samples, long Start);
}
