// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The proof each OS's hardware encoder passes so the recording needs no copies for missed slots (decision 3, option B): fed
/// only newly captured frames, each at its own slot on a 60 Hz frame clock with uneven gaps between them and no copy in the
/// gaps, the MP4 it finalizes gives each frame exactly its submitted presentation time, one sample per frame. The video
/// track's times are read from the container (<see cref="Mp4VideoTiming"/>), so no decoder re-times them. Each frame is
/// submitted no earlier than its slot in real time, as the frame clock paces it; the audio track is silence kept up to the
/// video, since a muxer that interleaves its tracks takes video only as far as the audio reaches.
/// </summary>
internal static class UnevenFrameTimesProof
{
    /// <summary>The frame clock's rate.</summary>
    internal const int FramesPerSecond = 60;

    /// <summary>The slots a frame is captured in: runs of consecutive slots, gaps of 9, 27, 58 and 60 slots, and an end run.</summary>
    internal static readonly long[] Slots = [0, 1, 2, 3, 12, 13, 40, 41, 42, 100, 160, 161, 162];

    private static readonly TimeSpan ReadyLimit = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Records <see cref="Slots"/> with a started encoder, the registered one, alone: <paramref name="draw"/> changes what
    /// the encoder captures before each frame, then the frame is captured, signalled on the registered window as the frames thread signals it, and submitted at its slot once its copy has finished. Ends and finalizes the
    /// recording and closes the encoder.
    /// </summary>
    /// <param name="encoder">The started encoder.</param>
    /// <param name="draw">Draws frame i's content into what the encoder captures.</param>
    /// <param name="pump">Keeps the OS's window and graphics moving while the encoder is busy.</param>
    /// <param name="clock">The real clock, which the hardware test gets: the frames are paced in real time.</param>
    internal static void Record(IVideoEncoder encoder, Action<int> draw, Action pump, TimeProvider clock)
    {
        AudioTrack audio = AudioTrack.Create();
        long started = clock.GetTimestamp();
        try
        {
            for (int i = 0; i < Slots.Length; i++)
            {
                long slot = Slots[i];
                draw(i);
                audio.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(slot, FramesPerSecond));
                while (clock.GetElapsedTime(started) < TimeSpan.FromSeconds((double)slot / FramesPerSecond) || !encoder.IsReadyForVideo)
                {
                    encoder.ThrowIfFailed();
                    Assert.True(clock.GetElapsedTime(started) < TimeSpan.FromSeconds((double)slot / FramesPerSecond) + ReadyLimit, "The encoder did not become ready within thirty seconds.");
                    audio.Drain();
                    pump();
                    Thread.Yield();
                }

                // As the frames thread does: the copy is submitted without waiting, the window signals the frame after it,
                // and the frame is handed to the encoder once the signal says its copy has finished.
                encoder.Capture(slot);
                ServiceLookup.Get<IDesktopWindow>().SignalFrame(slot);
                long copying = clock.GetTimestamp();
                while (!encoder.IsCaptured(slot))
                {
                    Assert.True(clock.GetElapsedTime(copying) < ReadyLimit, "The GPU did not finish the frame's copy within thirty seconds.");
                    pump();
                    Thread.Yield();
                }

                encoder.Submit(slot, FramesPerSecond);
            }

            audio.AdvanceSilenceTo(RecordingAudioTimeline.FrameSamplePosition(Slots[^1] + 1, FramesPerSecond));
            audio.Drain();
            encoder.EndVideo();
            audio.Finish();

            // Finalization runs off the thread that drives the recording, as the pipeline runs it.
            Task<bool> finishing = Task.Factory.StartNew(encoder.FinishWriting, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(finishing.WaitAsync(TimeSpan.FromSeconds(30), clock).GetAwaiter().GetResult(), "The encoder did not finalize the recording.");
        }
        finally
        {
            encoder.Close();
        }
    }

    /// <summary>
    /// Checks the finalized MP4: one video sample per captured frame, each at its submitted slot's time relative to the first,
    /// within a millisecond (or one tick of the track's timescale, when that is coarser).
    /// </summary>
    /// <param name="path">The MP4.</param>
    /// <param name="output">The test's output, which gets every sample's time and duration.</param>
    internal static void AssertTimes(string path, ITestOutputHelper output)
    {
        Mp4VideoTiming timing = Mp4VideoTiming.Read(ServiceLookup.Get<IFileReader>().ReadAllBytes(path));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Video track timescale {timing.Timescale}; submitted slots {string.Join(", ", Slots)} at {FramesPerSecond} per second."));
        output.WriteLine(timing.Describe());
        double[] presented = [.. timing.PresentationSeconds.Order()];
        Assert.Equal(Slots.Length, presented.Length);
        double tolerance = Math.Max(0.001, 1.0 / timing.Timescale);
        for (int i = 0; i < Slots.Length; i++)
        {
            double expected = (double)(Slots[i] - Slots[0]) / FramesPerSecond;
            double actual = presented[i] - presented[0];
            Assert.True(Math.Abs(actual - expected) <= tolerance, string.Create(CultureInfo.InvariantCulture, $"Frame {i} (slot {Slots[i]}) is presented at {actual:F6} s after the first, not {expected:F6} s: the encoder re-timed it."));
        }
    }
}
