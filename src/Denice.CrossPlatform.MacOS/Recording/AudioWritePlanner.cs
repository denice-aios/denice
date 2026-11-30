// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Recording;

/// <summary>
/// Decides what a recorder's audio track writes next, shared by every recorder: silence blocks up to the next packet's
/// position or the running silence target, then the packet. The recorder checks its encoder's readiness before each
/// planned write, performs it, and reports it with <see cref="Written"/>. Silence is written in blocks of at most
/// <see cref="SilenceBlockFrames"/>, and at most the configured number of blocks toward one target per drain, so a long
/// gap never stalls the caller. Not thread-safe: the owning recorder serializes every call.
/// </summary>
internal sealed class AudioWritePlanner
{
    /// <summary>The largest silence block, in sample frames.</summary>
    internal const int SilenceBlockFrames = 1024;

    private readonly int _maximumSilenceBlocks;
    private int _silenceBlocks;

    private AudioWritePlanner(int maximumSilenceBlocks) => _maximumSilenceBlocks = maximumSilenceBlocks;

    /// <summary>Gets the sample position after everything written so far.</summary>
    internal long WrittenPosition { get; private set; }

    /// <summary>Gets the end of the known silent interval.</summary>
    internal long SilenceTarget { get; private set; }

    /// <summary>Gets a value indicating whether the track is written up to its silence target.</summary>
    internal bool IsSilenceComplete => WrittenPosition >= SilenceTarget;

    /// <summary>Creates the planner of an empty track.</summary>
    /// <param name="maximumSilenceBlocks">The most silence blocks written toward one target in one drain.</param>
    /// <returns>The planner.</returns>
    internal static AudioWritePlanner Create(int maximumSilenceBlocks)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumSilenceBlocks);
        return new(maximumSilenceBlocks);
    }

    /// <summary>Extends the known silent interval; it never shrinks.</summary>
    /// <param name="samplePosition">The end of the known silent interval.</param>
    internal void ExtendSilence(long samplePosition) => SilenceTarget = Math.Max(SilenceTarget, samplePosition);

    /// <summary>Starts a drain, restoring the silence budget.</summary>
    internal void BeginDrain() => _silenceBlocks = 0;

    /// <summary>Plans the next write toward the silence target, with no packet queued.</summary>
    /// <returns>A silence block, or nothing.</returns>
    internal AudioWrite Next() => NextSilence(SilenceTarget);

    /// <summary>Plans the next write toward a queued packet: silence up to its position, then the packet.</summary>
    /// <param name="packetPosition">The packet's first sample position.</param>
    /// <param name="packetFrames">The packet's sample frames.</param>
    /// <returns>A silence block, the packet, or nothing.</returns>
    /// <exception cref="IOException">The packet overlaps samples already written.</exception>
    internal AudioWrite Next(long packetPosition, int packetFrames)
    {
        if (WrittenPosition < packetPosition)
        {
            return NextSilence(packetPosition);
        }

        if (packetPosition < WrittenPosition)
        {
            throw new IOException("Captured audio overlaps samples already submitted to the encoder.");
        }

        return new AudioWrite(AudioWriteKind.Packet, packetPosition, packetFrames);
    }

    /// <summary>Records a planned write the encoder accepted.</summary>
    /// <param name="write">The write returned by <c>Next</c>.</param>
    internal void Written(AudioWrite write)
    {
        switch (write.Kind)
        {
            case AudioWriteKind.Silence:
                WrittenPosition += write.Frames;
                _silenceBlocks++;
                break;
            case AudioWriteKind.Packet:
                WrittenPosition = write.Position + write.Frames;

                // The next packet, or the silence target after the last one, starts with a full budget.
                _silenceBlocks = 0;
                break;
            default:
                throw new ArgumentException("Only a planned silence block or packet can be written.", nameof(write));
        }
    }

    private AudioWrite NextSilence(long target)
    {
        if (WrittenPosition >= target || _silenceBlocks == _maximumSilenceBlocks)
        {
            return default;
        }

        return new AudioWrite(AudioWriteKind.Silence, WrittenPosition, checked((int)Math.Min(SilenceBlockFrames, target - WrittenPosition)));
    }
}
