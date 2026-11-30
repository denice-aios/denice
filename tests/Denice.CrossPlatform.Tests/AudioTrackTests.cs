// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Recording;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The shared recording audio track (the macOS and Windows AAC track inputs and the Linux audio appsrc alike), driven over
/// a test encoder input that accepts or refuses on demand: packets in order, silence for every gap in blocks, backpressure
/// held without loss, and the track ended once.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "The track takes the mixer's borrowed planar channel pointers.")]
public sealed unsafe class AudioTrackTests
{
    private const int Block = AudioWritePlanner.SilenceBlockFrames;
    private static readonly (bool Silent, long Position, int Frames)[] GapWrites = [(false, 0L, 480), (true, 480L, Block), (true, 480L + Block, 100), (false, 480L + Block + 100, 480)];
    private static readonly long[] QueuedPositions = [0L, 240L];
    private static readonly float[] Interleaved = [1f, -1f, 2f, -2f, 3f, -3f];
    private static readonly float[] FirstChannel = [1f, 2f];
    private static readonly float[] FirstPacket = [0.25f, -0.25f, 0.5f, -0.5f, 0.75f, -0.75f];
    private readonly TestInput _input = new();
    private readonly AudioTrack _track;

    /// <summary>Initializes a new instance of the <see cref="AudioTrackTests"/> class.</summary>
    public AudioTrackTests() => _track = AudioTrack.Create(_input, new FakeTimeProvider());

    [Fact]
    public void Append_InterleavesThePlanarChannelsAndWritesThePacketAtItsPosition()
    {
        Append(0, 3, 0.25f);

        TestInput.Block written = Assert.Single(_input.Blocks);
        Assert.Equal(new TestInput.Block(false, 0, 3, FirstPacket), written with { Samples = written.Samples[..6] });
        Assert.Equal(3, _track.WrittenPosition);
    }

    [Fact]
    public void ATrimmedPacket_WritesOnlyItsFramesAfterTheTrim_AtTheirOwnPosition()
    {
        Append(0, 2, 0.1f);

        // Placed at 1, one frame before the end of the audio already written.
        Append(1, 3, 0.25f, trimmed: 1);

        Assert.Equal(2, _input.Blocks.Count);
        TestInput.Block written = _input.Blocks[1];
        Assert.Equal(new TestInput.Block(false, 2, 2, FirstPacket[2..]), written with { Samples = written.Samples[..4] });
        Assert.Equal(4, _track.WrittenPosition);
    }

    [Fact]
    public void APacketTrimmedEntirely_QueuesAndWritesNothing()
    {
        Append(0, 3, 0.25f, trimmed: 3);

        Assert.Empty(_input.Blocks);
        Assert.Equal(0, _track.PendingPackets);
    }

    [Fact]
    public void CommittedPosition_CoversWrittenAudioAndCommittedSilence()
    {
        Append(0, 480, 0.1f);
        Assert.Equal(480, _track.CommittedPosition);

        _input.Ready = false;
        _track.AdvanceSilenceTo(2000);
        Assert.Equal(480, _track.WrittenPosition);
        Assert.Equal(2000, _track.CommittedPosition);
    }

    [Fact]
    public void AGapBeforeAPacket_IsFilledWithSilenceInBlocks()
    {
        Append(0, 480, 0.1f);
        Append(480 + Block + 100, 480, 0.1f);

        Assert.Equal(
            GapWrites,
            _input.Blocks.Select(block => (block.Silent, block.Position, block.Frames)));
        Assert.All(_input.Blocks.Where(block => block.Silent), block => Assert.All(block.Samples[..(2 * block.Frames)], sample => Assert.Equal(0f, sample)));
    }

    [Fact]
    public void Backpressure_KeepsPacketsQueuedInOrderUntilTheInputAcceptsThem()
    {
        _input.Ready = false;
        Append(0, 240, 0.1f);
        Append(240, 240, 0.2f);
        Assert.Empty(_input.Blocks);
        Assert.Equal(2, _track.PendingPackets);

        _input.Ready = true;
        _track.Drain();

        Assert.Equal(QueuedPositions, _input.Blocks.Select(block => block.Position));
        Assert.Equal(0, _track.PendingPackets);
    }

    [Fact]
    public void AdvanceSilenceTo_WritesAtMostTheDrainBudgetAndTheRestOnTheNextDrain()
    {
        _track.AdvanceSilenceTo(10 * Block);
        Assert.Equal(8, _input.Blocks.Count);

        _track.Drain();
        Assert.Equal(10, _input.Blocks.Count);
        Assert.Equal(10 * Block, _track.WrittenPosition);
    }

    [Fact]
    public void Finish_WritesEverythingThenEndsTheTrackOnce()
    {
        Append(0, 240, 0.1f);
        _track.AdvanceSilenceTo(240 + (3 * Block));

        _track.Finish();
        _track.Finish();

        Assert.Equal(240 + (3 * Block), _track.WrittenPosition);
        Assert.Equal(1, _input.Ends);
    }

    [Fact]
    public void Append_RejectsAnythingButTheMixers48KilohertzStereo_AndAnOverlappingPacket()
    {
        float[] left = new float[4];
        fixed (float* samples = left)
        {
            nint* planes = stackalloc nint[2] { (nint)samples, (nint)samples };
            Assert.Throws<IOException>(() => _track.Append((nint)planes, 1, 4, RecordingAudioTimeline.SampleRate, default));
            Assert.Throws<IOException>(() => _track.Append((nint)planes, 2, 4, 44_100, default));
        }

        Append(0, 100, 0.1f);
        Assert.Throws<IOException>(() => Append(50, 100, 0.1f));
    }

    [Fact]
    public void PlanarAudio_Interleave_CopiesEachChannelFrameByFrame_AndRejectsInvalidInput()
    {
        float[] left = [1f, 2f, 3f];
        float[] right = [-1f, -2f, -3f];
        fixed (float* l = left)
        {
            fixed (float* r = right)
            {
                nint* planes = stackalloc nint[2] { (nint)l, (nint)r };
                Assert.Equal(Interleaved, PlanarAudio.Interleave((nint)planes, 2, 3));
                Assert.Equal(FirstChannel, PlanarAudio.Interleave((nint)planes, 1, 2));
                Assert.Empty(PlanarAudio.Interleave((nint)planes, 2, 0));
                Assert.Throws<ArgumentOutOfRangeException>(() => PlanarAudio.Interleave((nint)planes, 0, 3));
            }
        }

        Assert.Throws<ArgumentNullException>(() => PlanarAudio.Interleave(0, 2, 3));
    }

    private void Append(long position, int frames, float scale, int trimmed = 0)
    {
        float[] left = Enumerable.Range(1, frames).Select(frame => frame * scale).ToArray();
        float[] right = left.Select(sample => -sample).ToArray();
        fixed (float* l = left)
        {
            fixed (float* r = right)
            {
                nint* planes = stackalloc nint[2] { (nint)l, (nint)r };
                _track.Append((nint)planes, 2, frames, RecordingAudioTimeline.SampleRate, new RecordingAudioTimeline.Placement(position, trimmed));
            }
        }
    }

    /// <summary>An encoder input that records each block and accepts while <see cref="Ready"/>.</summary>
    private sealed class TestInput : IAudioTrackInput
    {
        private const int SilenceLength = 2 * AudioWritePlanner.SilenceBlockFrames;

        public bool IsReady => Ready;

        internal bool Ready { get; set; } = true;

        internal List<Block> Blocks { get; } = [];

        internal int Ends { get; private set; }

        public void Write(float[] interleaved, int frames, long samplePosition) =>
            Blocks.Add(new Block(interleaved.Length == SilenceLength && interleaved.All(sample => sample == 0f), samplePosition, frames, [.. interleaved]));

        public void End() => Ends++;

        /// <summary>One written block.</summary>
        /// <param name="Silent">Whether it is a silence block.</param>
        /// <param name="Position">Its first sample position.</param>
        /// <param name="Frames">Its frames.</param>
        /// <param name="Samples">A copy of the samples it was given.</param>
        internal sealed record Block(bool Silent, long Position, int Frames, float[] Samples)
        {
            public bool Equals(Block? other) => other is not null && Silent == other.Silent && Position == other.Position && Frames == other.Frames && Samples.AsSpan().SequenceEqual(other.Samples);

            public override int GetHashCode() => HashCode.Combine(Silent, Position, Frames);
        }
    }
}
