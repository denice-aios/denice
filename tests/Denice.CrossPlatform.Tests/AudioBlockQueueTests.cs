// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The audio block queue that hands planar blocks from one thread to another (the mixer's render thread to the main thread,
/// the main thread to the recording's thread): each block comes out unchanged and in order, its samples exact across the
/// ring's end, and a writer with no room drops the block and counts it instead of growing. One thread plays both sides, so
/// nothing here waits on time.
/// </summary>
public sealed class AudioBlockQueueTests
{
    private static readonly float[] FirstLeft = [1f, 2f, 3f];
    private static readonly float[] FirstRight = [-1f, -2f, -3f];

    [Fact]
    public void AudioBlockQueue_ReturnsEachBlockUnchangedInOrder()
    {
        var queue = new AudioBlockQueue(32, 4);
        Assert.True(queue.TryWrite(FirstLeft, FirstRight, 100));
        Assert.True(queue.TryWrite([4f, 5f, 6f, -4f, -5f, -6f, 7f, 8f, 9f], 3, 200));
        var planar = new float[16];

        Assert.True(queue.TryRead(planar, out int channels, out int frames, out long stamp));
        Assert.Equal((2, 3, 100L), (channels, frames, stamp));
        Assert.Equal([1f, 2f, 3f, -1f, -2f, -3f], planar[..6]);
        Assert.True(queue.TryRead(planar, out channels, out frames, out stamp));
        Assert.Equal((3, 3, 200L), (channels, frames, stamp));
        Assert.Equal([4f, 5f, 6f, -4f, -5f, -6f, 7f, 8f, 9f], planar[..9]);
        Assert.False(queue.TryRead(planar, out _, out _, out _));
        Assert.Equal(0, queue.Dropped);
    }

    [Fact]
    public void AudioBlockQueue_KeepsSamplesExactAcrossTheRingEnd()
    {
        var queue = new AudioBlockQueue(16, 4);
        var planar = new float[16];
        for (int round = 0; round < 10; round++)
        {
            float[] block = [round * 10f, (round * 10f) + 1, (round * 10f) + 2, (round * 10f) + 3, (round * 10f) + 4];
            Assert.True(queue.TryWrite(block, block, round));
            Assert.True(queue.TryRead(planar, out int channels, out int frames, out long stamp));
            Assert.Equal((2, 5, (long)round), (channels, frames, stamp));
            Assert.Equal([.. block, .. block], planar[..10]);
        }
    }

    [Fact]
    public void AudioBlockQueue_DropsAndCountsWhenTheReaderFallsBehind()
    {
        var queue = new AudioBlockQueue(16, 2);
        Assert.True(queue.TryWrite([1f, 1f, 1f, 1f], [1f, 1f, 1f, 1f], 1));
        Assert.True(queue.TryWrite([2f, 2f, 2f, 2f], [2f, 2f, 2f, 2f], 2));
        Assert.False(queue.TryWrite([3f], [3f], 3));
        Assert.Equal(1, queue.Dropped);
        var planar = new float[8];
        Assert.True(queue.TryRead(planar, out _, out _, out long stamp));
        Assert.Equal(1, stamp);
        Assert.True(queue.TryWrite([4f], [4f], 4));
        Assert.True(queue.TryRead(planar, out _, out _, out stamp));
        Assert.Equal(2, stamp);
        Assert.True(queue.TryRead(planar, out _, out _, out stamp));
        Assert.Equal(4, stamp);
    }

    [Fact]
    public void AudioBlockQueue_DropsABlockLargerThanItsRoom()
    {
        var queue = new AudioBlockQueue(4, 4);
        Assert.False(queue.TryWrite([1f, 2f, 3f], [1f, 2f, 3f], 1));
        Assert.Equal(1, queue.Dropped);
        Assert.False(queue.TryRead(new float[8], out _, out _, out _));
    }

    [Fact]
    public void AudioBlockQueue_DropsABlockLongerThanTheReadersRoom_AndReadsTheNext()
    {
        var queue = new AudioBlockQueue(32, 4);
        Assert.True(queue.TryWrite([1f, 2f, 3f, 4f], [1f, 2f, 3f, 4f], 1));
        Assert.True(queue.TryWrite([5f], [6f], 2));
        var planar = new float[4];

        Assert.True(queue.TryRead(planar, out int channels, out int frames, out long stamp));
        Assert.Equal((2, 1, 2L), (channels, frames, stamp));
        Assert.Equal([5f, 6f], planar[..2]);
        Assert.Equal(1, queue.Dropped);
    }

    [Fact]
    public void AudioBlockQueue_KeepsMarksInOrderWithTheBlocks_AndPlainReadsPassThem()
    {
        var queue = new AudioBlockQueue(32, 8);
        Assert.True(queue.TryMark(2, 48_000, false));
        Assert.True(queue.TryWrite([1f], [-1f], 10));
        Assert.True(queue.TryMark(1, 20, false));
        Assert.True(queue.TryWrite([2f], [-2f], 30));
        var planar = new float[8];

        Assert.True(queue.TryRead(planar, out int mark, out _, out _, out long stamp));
        Assert.Equal((2, 48_000L), (mark, stamp));
        Assert.True(queue.TryRead(planar, out mark, out _, out int frames, out stamp));
        Assert.Equal((0, 1, 10L), (mark, frames, stamp));
        Assert.True(queue.TryRead(planar, out mark, out _, out _, out stamp));
        Assert.Equal((1, 20L), (mark, stamp));
        Assert.True(queue.TryRead(planar, out _, out _, out _, out stamp));
        Assert.Equal(30, stamp);

        Assert.True(queue.TryMark(3, 0, false));
        Assert.True(queue.TryWrite([4f], [-4f], 40));
        Assert.True(queue.TryRead(planar, out int channels, out frames, out stamp));
        Assert.Equal((2, 1, 40L), (channels, frames, stamp));
        Assert.Equal([4f, -4f], planar[..2]);
    }
}
