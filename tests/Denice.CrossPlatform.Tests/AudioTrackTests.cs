// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The shared recording audio track (the macOS and Windows AAC track inputs and the Linux audio appsrc alike), driven over
/// a test encoder input that accepts or refuses on demand: packets in order, silence for every gap in blocks, backpressure
/// held without loss, and the track ended once.
/// </summary>
public sealed class AudioTrackTests : IDisposable
{
    private const int Block = AudioWritePlanner.SilenceBlockFrames;
    private static readonly (bool Silent, long Position, int Frames)[] GapWrites = [(false, 0L, 480), (true, 480L, Block), (true, 480L + Block, 100), (false, 480L + Block + 100, 480)];
    private static readonly long[] QueuedPositions = [0L, 240L];
    private static readonly float[] Interleaved = [1f, -1f, 2f, -2f, 3f, -3f];
    private static readonly float[] FirstChannel = [1f, 2f];
    private static readonly float[] FirstPacket = [0.25f, -0.25f, 0.5f, -0.5f, 0.75f, -0.75f];
    private readonly TestInput _input = new();
    private readonly TestEncoder _encoder;
    private AudioTrack _track = null!;

    public AudioTrackTests() => _encoder = new TestEncoder(_input);

    public void Dispose() => _encoder.Dispose();

    [Fact]
    public void Append_InterleavesThePlanarChannelsAndWritesThePacketAtItsPosition()
    {
        using TestLayer layer = Begin();
        Append(0, 3, 0.25f);

        TestInput.Block written = Assert.Single(_input.Blocks);
        Assert.Equal(new TestInput.Block(false, 0, 3, FirstPacket), written with { Samples = written.Samples[..6] });
        Assert.Equal(3, _track.WrittenPosition);
    }

    [Fact]
    public void ATrimmedPacket_WritesOnlyItsFramesAfterTheTrim_AtTheirOwnPosition()
    {
        using TestLayer layer = Begin();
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
        using TestLayer layer = Begin();
        Append(0, 3, 0.25f, trimmed: 3);

        Assert.Empty(_input.Blocks);
        Assert.Equal(0, _track.PendingPackets);
    }

    [Fact]
    public void CommittedPosition_CoversWrittenAudioAndCommittedSilence()
    {
        using TestLayer layer = Begin();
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
        using TestLayer layer = Begin();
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
        using TestLayer layer = Begin();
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
        using TestLayer layer = Begin();
        _track.AdvanceSilenceTo(10 * Block);
        Assert.Equal(8, _input.Blocks.Count);

        _track.Drain();
        Assert.Equal(10, _input.Blocks.Count);
        Assert.Equal(10 * Block, _track.WrittenPosition);
    }

    [Fact]
    public void APacketAfterALongGap_LandsAfterAllTheSilenceBeforeIt()
    {
        using TestLayer layer = Begin();

        // Beyond one drain's eight blocks: the track keeps the packet until a later drain reaches its position.
        Append(10_000, 480, 0.5f);
        Assert.Equal(8, _input.Blocks.Count);
        _track.Drain();

        // 10,000 frames of silence: nine full 1024-frame blocks and one of 784, then the packet.
        Assert.Equal(11, _input.Blocks.Count);
        Assert.All(_input.Blocks.Take(10), block => Assert.True(block.Silent));
        Assert.Equal(Enumerable.Range(0, 10).Select(block => (long)block * Block), _input.Blocks.Take(10).Select(block => block.Position));
        Assert.Equal(10_000 - (9 * Block), _input.Blocks[9].Frames);
        Assert.Equal((false, 10_000L, 480), (_input.Blocks[10].Silent, _input.Blocks[10].Position, _input.Blocks[10].Frames));
        Assert.Equal(10_480, _track.WrittenPosition);

        _track.Finish();
        Assert.Equal(1, _input.Ends);
    }

    [Fact]
    public void Finish_WritesEverythingThenEndsTheTrackOnce()
    {
        using TestLayer layer = Begin();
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
        using TestLayer layer = Begin();
        float[] samples = new float[8];
        Assert.Throws<IOException>(() => _track.Append(samples, 1, 4, RecordingAudioTimeline.SampleRate, default));
        Assert.Throws<IOException>(() => _track.Append(samples, 2, 4, 44_100, default));

        Append(0, 100, 0.1f);
        Assert.Throws<IOException>(() => Append(50, 100, 0.1f));
    }

    [Fact]
    public void PlanarAudio_Interleave_CopiesEachChannelFrameByFrame_AndRejectsInvalidInput()
    {
        float[] planar = [1f, 2f, 3f, -1f, -2f, -3f];
        Assert.Equal(Interleaved, PlanarAudio.Interleave(planar, 2, 3));
        Assert.Equal(FirstChannel, PlanarAudio.Interleave(planar, 1, 2));
        Assert.Empty(PlanarAudio.Interleave(planar, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlanarAudio.Interleave(planar, 0, 3));
        Assert.Throws<ArgumentException>(() => PlanarAudio.Interleave(planar.AsSpan(0, 5), 2, 3));
    }

    /// <summary>
    /// Begins the test's layer: the registered encoder's audio input is the test input, the clock a fake one. The track is
    /// created on it.
    /// </summary>
    private TestLayer Begin()
    {
        TestLayer layer = TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(new FakeTimeProvider()).Use<IVideoEncoder>(_encoder);
        _track = AudioTrack.Create();
        return layer;
    }

    private void Append(long position, int frames, float scale, int trimmed = 0)
    {
        float[] left = Enumerable.Range(1, frames).Select(frame => frame * scale).ToArray();
        float[] planar = [.. left, .. left.Select(sample => -sample)];
        _track.Append(planar, 2, frames, RecordingAudioTimeline.SampleRate, new RecordingAudioTimeline.Placement(position, trimmed));
    }

    /// <summary>The registered encoder, as far as the audio track uses it: its audio input.</summary>
    private sealed class TestEncoder(TestInput input) : IVideoEncoder
    {
        public string Name => "test-encoder";

        public IAudioTrackInput Audio => input;

        public bool IsReadyForVideo => throw new NotSupportedException("The audio track does not write video.");

        public void Start(string path, SkiaSharp.SKSizeI size) => throw new NotSupportedException("The audio track does not start the encoder.");

        public void Capture(long frameIndex) => throw new NotSupportedException("The audio track does not write video.");

        public bool IsCaptured(long frameIndex) => throw new NotSupportedException("The audio track does not write video.");

        public void Submit(long frameIndex, int fps) => throw new NotSupportedException("The audio track does not write video.");

        public void SubmitHeld(long frameIndex, int fps) => throw new NotSupportedException("The audio track does not write video.");

        public void EndVideo() => throw new NotSupportedException("The audio track does not write video.");

        public bool FinishWriting() => throw new NotSupportedException("The audio track does not finish the encoder.");

        public void Cancel() => throw new NotSupportedException("The audio track does not cancel the encoder.");

        public void Close() => throw new NotSupportedException("The audio track does not close the encoder.");

        public void ThrowIfFailed() => throw new NotSupportedException("The audio track does not check the encoder.");

        public void Dispose()
        {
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
