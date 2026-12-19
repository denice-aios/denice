// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Audio;

/// <summary>
/// Hands planar audio blocks (each channel's frames, one channel after another) from one thread to another: the mixer's
/// render thread to the main thread, and the main thread to the recording's thread. One writer and one reader; its room is
/// made once, so the writer never blocks or allocates ([AllocationFree], which DN0118 checks), and drops a block it has no
/// room for, counting it. A writer may also queue a mark, a block with no samples and a number of its own, so what it
/// marks (a stream's start, stop or end of silence) comes out in order with the audio around it.
/// </summary>
internal sealed class AudioBlockQueue
{
    private readonly float[] _samples;
    private readonly int[] _blockMarks;
    private readonly int[] _blockChannels;
    private readonly int[] _blockFrames;
    private readonly long[] _blockStart;
    private readonly long[] _blockStamp;
    private readonly int _reservedForMarks;
    private long _samplesWritten;
    private long _samplesRead;
    private long _blocksWritten;
    private long _blocksRead;
    private long _dropped;
    private long _droppedMarks;

    /// <summary>Initializes a new instance of the <see cref="AudioBlockQueue"/> class.</summary>
    /// <param name="capacitySamples">Samples held, every channel's, before the writer drops.</param>
    /// <param name="capacityBlocks">Blocks held before the writer drops.</param>
    internal AudioBlockQueue(int capacitySamples, int capacityBlocks)
        : this(capacitySamples, capacityBlocks, 0)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="AudioBlockQueue"/> class, with room kept for marks.</summary>
    /// <param name="capacitySamples">Samples held, every channel's, before the writer drops.</param>
    /// <param name="capacityBlocks">Blocks and marks held before the writer drops.</param>
    /// <param name="reservedForMarks">Of those, how many only a mark that may use the reserve can take.</param>
    internal AudioBlockQueue(int capacitySamples, int capacityBlocks, int reservedForMarks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(reservedForMarks);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(reservedForMarks, capacityBlocks);
        _reservedForMarks = reservedForMarks;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacitySamples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityBlocks);
        _samples = new float[capacitySamples];
        _blockMarks = new int[capacityBlocks];
        _blockChannels = new int[capacityBlocks];
        _blockFrames = new int[capacityBlocks];
        _blockStart = new long[capacityBlocks];
        _blockStamp = new long[capacityBlocks];
    }

    /// <summary>Gets the number of blocks the writer dropped because the reader fell behind.</summary>
    [AllocationFree]
    internal long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Gets the number of marks the writer dropped because the reader fell behind.</summary>
    [AllocationFree]
    internal long DroppedMarks => Interlocked.Read(ref _droppedMarks);

    /// <summary>Copies one stereo block in, the left channel then the right; called only by the writer.</summary>
    /// <param name="left">The left channel.</param>
    /// <param name="right">The right channel, as long as the left.</param>
    /// <param name="stamp">The block's time, in the writer's own units.</param>
    /// <returns>Whether the block was queued.</returns>
    [AllocationFree]
    internal bool TryWrite(ReadOnlySpan<float> left, ReadOnlySpan<float> right, long stamp) => TryWrite(left, right, 0, 2, left.Length, stamp, false);

    /// <summary>Copies one planar block in; called only by the writer.</summary>
    /// <param name="planar">Each channel's frames, one channel after another.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <param name="stamp">The block's time, in the writer's own units.</param>
    /// <returns>Whether the block was queued.</returns>
    [AllocationFree]
    internal bool TryWrite(ReadOnlySpan<float> planar, int frames, long stamp) =>
        frames > 0 && planar.Length % frames == 0 ? TryWrite(planar, [], 0, planar.Length / frames, frames, stamp, false) : throw new ArgumentException("A planar block holds whole channels of its frames.", nameof(planar));

    /// <summary>Queues a mark, in order with the blocks; called only by the writer.</summary>
    /// <param name="mark">The mark's number, above 0; audio blocks read as mark 0.</param>
    /// <param name="stamp">The mark's value.</param>
    /// <param name="mayUseReserve">Whether the mark may take the room kept for marks, which blocks never take.</param>
    /// <returns>Whether the mark was queued.</returns>
    [AllocationFree]
    internal bool TryMark(int mark, long stamp, bool mayUseReserve) =>
        mark > 0 ? TryWrite([], [], mark, 0, 0, stamp, mayUseReserve) : throw new ArgumentOutOfRangeException(nameof(mark), mark, "A mark's number is above 0.");

    /// <summary>Copies the oldest audio block out, passing any mark; called only by the reader.</summary>
    /// <param name="planar">Receives the block's channels, one after another.</param>
    /// <param name="channels">The block's channel count.</param>
    /// <param name="frames">The block's frames per channel.</param>
    /// <param name="stamp">The block's time.</param>
    /// <returns>Whether a block was read.</returns>
    [AllocationFree]
    internal bool TryRead(Span<float> planar, out int channels, out int frames, out long stamp)
    {
        while (TryRead(planar, out int mark, out channels, out frames, out stamp))
        {
            if (mark == 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Copies the oldest block or mark out; called only by the reader. A block longer than the reader's room is dropped and
    /// counted.
    /// </summary>
    /// <param name="planar">Receives the block's channels, one after another.</param>
    /// <param name="mark">The mark's number, or 0 for an audio block.</param>
    /// <param name="channels">The block's channel count.</param>
    /// <param name="frames">The block's frames per channel.</param>
    /// <param name="stamp">The block's time, or the mark's value.</param>
    /// <returns>Whether a block or a mark was read.</returns>
    [AllocationFree]
    internal bool TryRead(Span<float> planar, out int mark, out int channels, out int frames, out long stamp)
    {
        for (long blocks = Volatile.Read(ref _blocksRead); blocks != Volatile.Read(ref _blocksWritten); blocks++)
        {
            int slot = (int)(blocks % _blockFrames.Length);
            mark = _blockMarks[slot];
            channels = _blockChannels[slot];
            frames = _blockFrames[slot];
            stamp = _blockStamp[slot];
            long start = _blockStart[slot];
            int samples = channels * frames;
            bool fits = samples <= planar.Length;
            if (fits)
            {
                CopyOut(_samples, start, planar[..samples]);
            }
            else
            {
                Interlocked.Increment(ref _dropped);
            }

            Volatile.Write(ref _samplesRead, start + samples);
            Volatile.Write(ref _blocksRead, blocks + 1);
            if (fits)
            {
                return true;
            }
        }

        mark = 0;
        channels = 0;
        frames = 0;
        stamp = 0;
        return false;
    }

    [AllocationFree]
    private static void Copy(ReadOnlySpan<float> source, float[] ring, long start)
    {
        int offset = (int)(start % ring.Length);
        int first = Math.Min(source.Length, ring.Length - offset);
        source[..first].CopyTo(ring.AsSpan(offset));
        source[first..].CopyTo(ring);
    }

    [AllocationFree]
    private static void CopyOut(float[] ring, long start, Span<float> destination)
    {
        int offset = (int)(start % ring.Length);
        int first = Math.Min(destination.Length, ring.Length - offset);
        ring.AsSpan(offset, first).CopyTo(destination);
        ring.AsSpan(0, destination.Length - first).CopyTo(destination[first..]);
    }

    // Copies a block in as two parts one after another (a stereo block's channels, a planar block and nothing, or a mark's
    // nothing).
    [AllocationFree]
    private bool TryWrite(ReadOnlySpan<float> first, ReadOnlySpan<float> second, int mark, int channels, int frames, long stamp, bool mayUseReserve)
    {
        int samples = first.Length + second.Length;
        long blocks = Volatile.Read(ref _blocksWritten);
        long start = Volatile.Read(ref _samplesWritten);
        int room = mayUseReserve ? _blockFrames.Length : _blockFrames.Length - _reservedForMarks;
        if (blocks - Volatile.Read(ref _blocksRead) >= room || start + samples - Volatile.Read(ref _samplesRead) > _samples.Length)
        {
            if (mark == 0)
            {
                Interlocked.Increment(ref _dropped);
            }
            else
            {
                Interlocked.Increment(ref _droppedMarks);
            }

            return false;
        }

        Copy(first, _samples, start);
        Copy(second, _samples, start + first.Length);
        int slot = (int)(blocks % _blockFrames.Length);
        _blockMarks[slot] = mark;
        _blockChannels[slot] = channels;
        _blockFrames[slot] = frames;
        _blockStart[slot] = start;
        _blockStamp[slot] = stamp;
        Volatile.Write(ref _samplesWritten, start + samples);
        Volatile.Write(ref _blocksWritten, blocks + 1);
        return true;
    }
}
