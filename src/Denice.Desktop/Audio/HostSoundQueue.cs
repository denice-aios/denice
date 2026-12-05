// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;

namespace Denice.Desktop.Audio;

/// <summary>
/// The host's own sounds waiting to be mixed, played one after another. The main thread queues them; the render thread
/// adds them into its cycle at unity gain, so they reach the speakers and the recording with everything else the mixer
/// plays.
/// </summary>
internal sealed class HostSoundQueue
{
    private readonly ConcurrentQueue<HostSound> _sounds = new();
    private HostSound? _current;
    private int _offset;
    private long _mixed;
    private long _queued;

    /// <summary>Gets every host sound frame mixed into the output.</summary>
    internal long Mixed => Interlocked.Read(ref _mixed);

    /// <summary>Gets every host sound frame queued so far.</summary>
    internal long Queued => Interlocked.Read(ref _queued);

    /// <summary>Queues a sound to play after any queued before it; main thread.</summary>
    /// <param name="sound">The sound.</param>
    internal void Enqueue(HostSound sound)
    {
        ArgumentNullException.ThrowIfNull(sound);
        Interlocked.Add(ref _queued, sound.Frames);
        _sounds.Enqueue(sound);
    }

    /// <summary>Adds queued sound to both channels; render thread only, no locks or allocation.</summary>
    /// <param name="left">The left channel to add to.</param>
    /// <param name="right">The right channel to add to.</param>
    /// <returns>The frames of host sound mixed in this call.</returns>
    internal int MixInto(Span<float> left, Span<float> right)
    {
        int frames = Math.Min(left.Length, right.Length);
        int frame = 0;
        while (frame < frames)
        {
            if (_current is null || _offset >= _current.Frames)
            {
                if (!_sounds.TryDequeue(out _current))
                {
                    _current = null;
                    break;
                }

                _offset = 0;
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
        }

        Interlocked.Add(ref _mixed, frame);
        return frame;
    }
}
