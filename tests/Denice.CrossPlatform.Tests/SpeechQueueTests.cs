// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The speech queue on every OS: a clear from another thread while the render thread is mixing never makes the render
/// thread mix a later block out of order (issue #227).
/// </summary>
public sealed class SpeechQueueTests
{
    private const int Blocks = 64;
    private const int BlockFrames = 480;
    private const int CycleFrames = 240;
    private const int Trials = 2000;

    [Fact]
    public void AClearDuringMixingNeverLetsALaterBlockPlayOutOfOrder()
    {
        var failures = new List<string>();
        for (int trial = 0; trial < Trials && failures.Count == 0; trial++)
        {
            int[] mixed = MixWhileClearing(trial);
            for (int index = 0; index < mixed.Length; index++)
            {
                if (mixed[index] != index + 1)
                {
                    failures.Add($"trial {trial}: blocks mixed in the order {string.Join(",", mixed)}");
                    break;
                }
            }
        }

        Assert.True(failures.Count == 0, $"a clear let the render thread mix a block out of order: {string.Join("; ", failures)}");
    }

    // Queues blocks tagged 1, 2, 3 and so on; the render thread mixes them in cycles while this thread clears once, at a
    // moment that varies with the trial. Returns the tags in the order they were mixed, each block once.
    private static int[] MixWhileClearing(int trial)
    {
        var speech = new SpeechQueue();
        for (int block = 1; block <= Blocks; block++)
        {
            speech.Enqueue(Enumerable.Repeat((float)block, BlockFrames).ToArray());
        }

        var order = new List<int>();
        using var start = new ManualResetEventSlim();
        int cleared = 0;
        var render = new Thread(() =>
        {
            float[] left = new float[CycleFrames];
            float[] right = new float[CycleFrames];
            start.Wait();
            int frames = CycleFrames;
            while (frames > 0 || Volatile.Read(ref cleared) == 0)
            {
                Array.Clear(left);
                Array.Clear(right);
                frames = speech.MixInto(left, right);
                for (int frame = 0; frame < frames; frame++)
                {
                    int tag = (int)left[frame];
                    if (order.Count == 0 || order[^1] != tag)
                    {
                        order.Add(tag);
                    }
                }
            }
        });
        render.Start();
        start.Set();
        Thread.SpinWait((trial * 7919) % 20000);
        speech.Clear();
        Volatile.Write(ref cleared, 1);
        render.Join();
        return [.. order];
    }
}
