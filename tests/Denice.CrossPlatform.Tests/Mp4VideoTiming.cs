// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The presentation times an MP4's video track gives its samples, read from the container itself with
/// <see cref="Mp4Track"/>'s box reader, the same way on every OS: what the encoder and its muxer wrote, before any player or
/// decoder re-times it. It reads a plain movie (the sample table's stts and ctts) and a fragmented one (each fragment's tfdt
/// and trun, with tfhd and trex defaults), and applies the track's edit list: empty edits delay the track, and the first
/// media edit's start is the track's zero.
/// </summary>
internal sealed class Mp4VideoTiming
{
    private readonly List<long> _durations = [];
    private readonly List<long> _offsets = [];
    private readonly List<long> _decodeStarts = [];
    private uint _trackId;
    private long _movieTimescale;
    private long _emptyEdit;
    private long _mediaStart;
    private long _nextDecode;
    private long _defaultDuration;

    private Mp4VideoTiming()
    {
    }

    /// <summary>Gets the video track's timescale, in ticks per second.</summary>
    internal long Timescale { get; private set; }

    /// <summary>Gets each video sample's presentation time in seconds, in decode order.</summary>
    internal IReadOnlyList<double> PresentationSeconds { get; private set; } = [];

    /// <summary>Gets each video sample's duration in seconds, in decode order.</summary>
    internal IReadOnlyList<double> DurationSeconds { get; private set; } = [];

    /// <summary>Reads the video track's sample times from an MP4.</summary>
    /// <param name="mp4">The file's bytes.</param>
    /// <returns>The video track's timing.</returns>
    internal static Mp4VideoTiming Read(byte[] mp4)
    {
        var timing = new Mp4VideoTiming();
        timing.ReadMovie(Required(mp4, "moov"));
        foreach (ReadOnlyMemory<byte> moof in All(mp4, "moof"))
        {
            timing.ReadFragment(moof);
        }

        if (timing._durations.Count == 0)
        {
            throw new InvalidDataException("The MP4's video track has no samples.");
        }

        double emptySeconds = timing._movieTimescale == 0 ? 0 : (double)timing._emptyEdit / timing._movieTimescale;
        timing.PresentationSeconds = [.. timing._decodeStarts.Select((decode, i) => emptySeconds + ((double)(decode + timing._offsets[i] - timing._mediaStart) / timing.Timescale))];
        timing.DurationSeconds = [.. timing._durations.Select(duration => (double)duration / timing.Timescale)];
        return timing;
    }

    /// <summary>Describes every sample's presentation time and duration, for the test's output.</summary>
    /// <returns>One line per sample.</returns>
    internal string Describe() => string.Join(
        '\n',
        PresentationSeconds.Select((pts, i) => string.Create(CultureInfo.InvariantCulture, $"sample {i}: pts {pts:F6} s, duration {DurationSeconds[i]:F6} s")));

    private static ReadOnlyMemory<byte> Required(ReadOnlyMemory<byte> parent, string type) =>
        Mp4Track.Child(parent, type) ?? throw new InvalidDataException($"The MP4 has no {type} box where one is required.");

    private static IEnumerable<ReadOnlyMemory<byte>> All(ReadOnlyMemory<byte> parent, string type) =>
        Mp4Track.Boxes(parent).Where(box => string.Equals(box.Type, type, StringComparison.Ordinal)).Select(box => box.Body);

    private static uint U32(ReadOnlySpan<byte> data, ref int at)
    {
        uint value = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
        at += 4;
        return value;
    }

    private static long U64(ReadOnlySpan<byte> data, ref int at)
    {
        long value = (long)BinaryPrimitives.ReadUInt64BigEndian(data[at..]);
        at += 8;
        return value;
    }

    // The 32-bit field after a full box's version, flags and its creation and modification times (64-bit in version 1):
    // the timescale of mvhd and mdhd, the track id of tkhd.
    private static uint AfterTimes(ReadOnlySpan<byte> header) => BinaryPrimitives.ReadUInt32BigEndian(header[(header[0] == 1 ? 20 : 12)..]);

    private void ReadMovie(ReadOnlyMemory<byte> moov)
    {
        _movieTimescale = AfterTimes(Required(moov, "mvhd").Span);
        foreach (ReadOnlyMemory<byte> trak in All(moov, "trak"))
        {
            ReadOnlyMemory<byte> mdia = Required(trak, "mdia");
            if (!string.Equals(Encoding.ASCII.GetString(Required(mdia, "hdlr").Span.Slice(8, 4)), "vide", StringComparison.Ordinal))
            {
                continue;
            }

            _trackId = AfterTimes(Required(trak, "tkhd").Span);
            Timescale = AfterTimes(Required(mdia, "mdhd").Span);
            if (Mp4Track.Child(trak, "edts") is { } edts && Mp4Track.Child(edts, "elst") is { } elst)
            {
                ReadEdits(elst.Span);
            }

            ReadSampleTable(Required(Required(mdia, "minf"), "stbl"));
            if (Mp4Track.Child(moov, "mvex") is { } mvex)
            {
                foreach (ReadOnlyMemory<byte> trex in All(mvex, "trex"))
                {
                    if (BinaryPrimitives.ReadUInt32BigEndian(trex.Span[4..]) == _trackId)
                    {
                        _defaultDuration = BinaryPrimitives.ReadUInt32BigEndian(trex.Span[12..]);
                    }
                }
            }

            return;
        }

        throw new InvalidDataException("The MP4 has no video track.");
    }

    private void ReadEdits(ReadOnlySpan<byte> elst)
    {
        int at = 4;
        uint entries = U32(elst, ref at);
        bool version1 = elst[0] == 1;
        for (uint entry = 0; entry < entries; entry++)
        {
            long duration = version1 ? U64(elst, ref at) : U32(elst, ref at);
            long mediaTime = version1 ? U64(elst, ref at) : (int)U32(elst, ref at);
            at += 4;
            if (mediaTime == -1)
            {
                _emptyEdit += duration;
                continue;
            }

            _mediaStart = mediaTime;
            return;
        }
    }

    private void ReadSampleTable(ReadOnlyMemory<byte> stbl)
    {
        ReadOnlySpan<byte> stts = Required(stbl, "stts").Span;
        int at = 4;
        uint entries = U32(stts, ref at);
        for (uint entry = 0; entry < entries; entry++)
        {
            uint count = U32(stts, ref at);
            uint delta = U32(stts, ref at);
            for (uint sample = 0; sample < count; sample++)
            {
                Add(delta, 0);
            }
        }

        if (Mp4Track.Child(stbl, "ctts") is not { } cttsBox)
        {
            return;
        }

        ReadOnlySpan<byte> ctts = cttsBox.Span;
        at = 4;
        entries = U32(ctts, ref at);
        int index = 0;
        for (uint entry = 0; entry < entries; entry++)
        {
            uint count = U32(ctts, ref at);
            uint stored = U32(ctts, ref at);
            long offset = ctts[0] == 1 ? (int)stored : stored;
            for (uint sample = 0; sample < count; sample++)
            {
                _offsets[index++] = offset;
            }
        }
    }

    private void ReadFragment(ReadOnlyMemory<byte> moof)
    {
        foreach (ReadOnlyMemory<byte> traf in All(moof, "traf"))
        {
            ReadOnlySpan<byte> tfhd = Required(traf, "tfhd").Span;
            uint flags = BinaryPrimitives.ReadUInt32BigEndian(tfhd) & 0xFFFFFF;
            int at = 4;
            if (U32(tfhd, ref at) != _trackId)
            {
                continue;
            }

            at += (flags & 0x1) != 0 ? 8 : 0;
            at += (flags & 0x2) != 0 ? 4 : 0;
            long duration = (flags & 0x8) != 0 ? U32(tfhd, ref at) : _defaultDuration;
            if (Mp4Track.Child(traf, "tfdt") is { } tfdtBox)
            {
                ReadOnlySpan<byte> tfdt = tfdtBox.Span;
                int position = 4;
                _nextDecode = tfdt[0] == 1 ? U64(tfdt, ref position) : U32(tfdt, ref position);
            }

            foreach (ReadOnlyMemory<byte> trun in All(traf, "trun"))
            {
                ReadRun(trun.Span, duration);
            }
        }
    }

    private void ReadRun(ReadOnlySpan<byte> trun, long defaultDuration)
    {
        uint flags = BinaryPrimitives.ReadUInt32BigEndian(trun) & 0xFFFFFF;
        int at = 4;
        uint samples = U32(trun, ref at);
        at += (flags & 0x1) != 0 ? 4 : 0;
        at += (flags & 0x4) != 0 ? 4 : 0;
        for (uint sample = 0; sample < samples; sample++)
        {
            long duration = (flags & 0x100) != 0 ? U32(trun, ref at) : defaultDuration;
            at += (flags & 0x200) != 0 ? 4 : 0;
            at += (flags & 0x400) != 0 ? 4 : 0;
            long offset = 0;
            if ((flags & 0x800) != 0)
            {
                uint stored = U32(trun, ref at);
                offset = trun[0] == 1 ? (int)stored : stored;
            }

            Add(duration, offset);
        }
    }

    private void Add(long duration, long offset)
    {
        _decodeStarts.Add(_nextDecode);
        _durations.Add(duration);
        _offsets.Add(offset);
        _nextDecode += duration;
    }
}
