// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Audio;

/// <summary>
/// The host's own sounds waiting to be mixed, played one after another, each from its planned moment. The main thread
/// queues them; the render thread adds them into its cycle at unity gain, so they reach the speakers and the recording with
/// everything else the mixer plays. A sound starts at the sample of its planned moment on the host clock the cycles are
/// stamped with, whatever else the run is doing then; a sound whose moment has passed when it reaches a cycle starts at
/// that cycle's first free sample, and is never cut.
/// </summary>
internal sealed class HostSoundQueue
{
    private const long NanosecondsPerSecond = 1_000_000_000;
    private readonly ConcurrentQueue<Planned> _sounds = new();
    private HostSound? _current;
    private int _offset;
    private long _mixed;
    private long _queued;

    /// <summary>Gets every host sound frame mixed into the output.</summary>
    internal long Mixed => Interlocked.Read(ref _mixed);

    /// <summary>Gets every host sound frame queued so far.</summary>
    internal long Queued => Interlocked.Read(ref _queued);

    /// <summary>Queues a sound to play from its planned moment, after any queued before it; main thread.</summary>
    /// <param name="sound">The sound.</param>
    /// <param name="atNanoseconds">The moment its first frame plays, on the host clock the cycles are stamped with.</param>
    internal void Enqueue(HostSound sound, long atNanoseconds)
    {
        ArgumentNullException.ThrowIfNull(sound);
        Interlocked.Add(ref _queued, sound.Frames);
        _sounds.Enqueue(new Planned(sound, atNanoseconds));
    }

    /// <summary>Adds queued sound to both channels; render thread only, no locks or allocation.</summary>
    /// <param name="left">The left channel to add to.</param>
    /// <param name="right">The right channel to add to.</param>
    /// <param name="hostNanoseconds">The cycle's first frame on the host clock.</param>
    /// <returns>The frames of host sound mixed in this call.</returns>
    internal int MixInto(Span<float> left, Span<float> right, long hostNanoseconds)
    {
        int frames = Math.Min(left.Length, right.Length);
        int frame = 0;
        int mixed = 0;
        while (frame < frames)
        {
            if (_current is null || _offset >= _current.Frames)
            {
                _current = null;
                if (!_sounds.TryPeek(out Planned next))
                {
                    break;
                }

                int start = StartFrame(next.AtNanoseconds, hostNanoseconds, frames);
                if (start >= frames)
                {
                    break;
                }

                _ = _sounds.TryDequeue(out _);
                _current = next.Sound;
                _offset = 0;
                frame = Math.Max(frame, start);
            }

            int take = Math.Min(frames - frame, _current.Frames - _offset);
            ReadOnlySpan<float> soundLeft = _current.Left.Slice(_offset, take);
            ReadOnlySpan<float> soundRight = _current.Right.Slice(_offset, take);
            for (int index = 0; index < take; index++)
            {
                left[frame + index] += soundLeft[index];
                right[frame + index] += soundRight[index];
            }

            _offset += take;
            frame += take;
            mixed += take;
        }

        Interlocked.Add(ref _mixed, mixed);
        return mixed;
    }

    /// <summary>
    /// Gets the cycle's frame nearest a planned moment: its first once the moment has passed, its length when the moment
    /// lies beyond the cycle.
    /// </summary>
    private static int StartFrame(long atNanoseconds, long hostNanoseconds, int frames)
    {
        if (atNanoseconds <= hostNanoseconds)
        {
            return 0;
        }

        long ahead = atNanoseconds - hostNanoseconds;
        if (ahead > (frames + 1L) * NanosecondsPerSecond / MixerCore.SampleRate)
        {
            return frames;
        }

        return (int)Math.Min(frames, ((ahead * MixerCore.SampleRate) + (NanosecondsPerSecond / 2)) / NanosecondsPerSecond);
    }

    /// <summary>A queued sound and the moment it plays from.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Planned(HostSound Sound, long AtNanoseconds);
}
