// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The presentation times an MP4's video track gives its samples, read from the container itself, the same way on every
/// OS: what the encoder and its muxer wrote, before any player or decoder re-times it. It reads a plain movie (the sample
/// table's stts and ctts) and a fragmented one (each fragment's tfdt and trun, with tfhd and trex defaults), and applies the
/// track's edit list: empty edits delay the track, and the first media edit's start is the track's zero.
/// </summary>
internal sealed class Mp4VideoTiming
{
    private readonly List<long> _durations = [];
    private readonly List<long> _offsets = [];
    private readonly List<long> _decodeStarts = [];
    private uint _trackId;
    private long _timescale;
    private long _movieTimescale;
    private long _emptyEdit;
    private long _mediaStart;
    private long _nextDecode;
    private long _defaultDuration;

    private Mp4VideoTiming()
    {
    }

    /// <summary>Gets the video track's timescale, in ticks per second.</summary>
    internal long Timescale => _timescale;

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
        ReadOnlySpan<byte> file = mp4;
        timing.ReadMovie(Child(file, "moov"));
        foreach (Range fragment in Children(file, "moof"))
        {
            timing.ReadFragment(file[fragment]);
        }

        if (timing._durations.Count == 0)
        {
            throw new InvalidDataException("The MP4's video track has no samples.");
        }

        double emptySeconds = timing._movieTimescale == 0 ? 0 : (double)timing._emptyEdit / timing._movieTimescale;
        timing.PresentationSeconds = [.. timing._decodeStarts.Select((decode, i) => emptySeconds + ((double)(decode + timing._offsets[i] - timing._mediaStart) / timing._timescale))];
        timing.DurationSeconds = [.. timing._durations.Select(duration => (double)duration / timing._timescale)];
        return timing;
    }

    /// <summary>Describes every sample's presentation time and duration, for the test's output.</summary>
    /// <returns>One line per sample.</returns>
    internal string Describe() => string.Join(
        '\n',
        PresentationSeconds.Select((pts, i) => string.Create(CultureInfo.InvariantCulture, $"sample {i}: pts {pts:F6} s, duration {DurationSeconds[i]:F6} s")));

    private static ReadOnlySpan<byte> Body(ReadOnlySpan<byte> box) => box[(BinaryPrimitives.ReadUInt32BigEndian(box) == 1 ? 16 : 8)..];

    private static Range[] Children(ReadOnlySpan<byte> container, string type)
    {
        var found = new List<Range>();
        int at = 0;
        while (at + 8 <= container.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(container[at..]);
            if (size == 1)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(container[(at + 8)..]);
            }
            else if (size == 0)
            {
                size = container.Length - at;
            }

            if (size < 8 || at + size > container.Length)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"An MP4 box at {at} has size {size}."));
            }

            if (string.Equals(Encoding.ASCII.GetString(container.Slice(at + 4, 4)), type, StringComparison.Ordinal))
            {
                found.Add(new Range(at, (int)(at + size)));
            }

            at += (int)size;
        }

        return [.. found];
    }

    private static ReadOnlySpan<byte> Child(ReadOnlySpan<byte> container, string type) =>
        TryChild(container, type, out ReadOnlySpan<byte> body) ? body : throw new InvalidDataException($"The MP4 has no {type} box where one is required.");

    private static bool TryChild(ReadOnlySpan<byte> container, string type, out ReadOnlySpan<byte> body)
    {
        Range[] found = Children(container, type);
        body = found.Length == 0 ? default : Body(container[found[0]]);
        return found.Length != 0;
    }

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

    private void ReadMovie(ReadOnlySpan<byte> moov)
    {
        ReadOnlySpan<byte> mvhd = Child(moov, "mvhd");
        _movieTimescale = BinaryPrimitives.ReadUInt32BigEndian(mvhd[(mvhd[0] == 1 ? 20 : 12)..]);
        foreach (Range track in Children(moov, "trak"))
        {
            ReadOnlySpan<byte> trak = Body(moov[track]);
            ReadOnlySpan<byte> mdia = Child(trak, "mdia");
            ReadOnlySpan<byte> hdlr = Child(mdia, "hdlr");
            if (!string.Equals(Encoding.ASCII.GetString(hdlr.Slice(8, 4)), "vide", StringComparison.Ordinal))
            {
                continue;
            }

            ReadOnlySpan<byte> tkhd = Child(trak, "tkhd");
            _trackId = BinaryPrimitives.ReadUInt32BigEndian(tkhd[(tkhd[0] == 1 ? 20 : 12)..]);
            ReadOnlySpan<byte> mdhd = Child(mdia, "mdhd");
            _timescale = BinaryPrimitives.ReadUInt32BigEndian(mdhd[(mdhd[0] == 1 ? 20 : 12)..]);
            if (TryChild(trak, "edts", out ReadOnlySpan<byte> edts) && TryChild(edts, "elst", out ReadOnlySpan<byte> elst))
            {
                ReadEdits(elst);
            }

            ReadSampleTable(Child(Child(mdia, "minf"), "stbl"));
            if (TryChild(moov, "mvex", out ReadOnlySpan<byte> mvex))
            {
                foreach (Range trex in Children(mvex, "trex"))
                {
                    ReadOnlySpan<byte> defaults = Body(mvex[trex]);
                    if (BinaryPrimitives.ReadUInt32BigEndian(defaults[4..]) == _trackId)
                    {
                        _defaultDuration = BinaryPrimitives.ReadUInt32BigEndian(defaults[12..]);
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

    private void ReadSampleTable(ReadOnlySpan<byte> stbl)
    {
        ReadOnlySpan<byte> stts = Child(stbl, "stts");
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

        if (TryChild(stbl, "ctts", out ReadOnlySpan<byte> ctts))
        {
            at = 4;
            entries = U32(ctts, ref at);
            int index = 0;
            for (uint entry = 0; entry < entries; entry++)
            {
                uint count = U32(ctts, ref at);
                long offset = ctts[0] == 1 ? (int)U32(ctts, ref at) : U32(ctts, ref at);
                for (uint sample = 0; sample < count; sample++)
                {
                    _offsets[index++] = offset;
                }
            }
        }
    }

    private void ReadFragment(ReadOnlySpan<byte> moof)
    {
        ReadOnlySpan<byte> fragment = Body(moof);
        foreach (Range part in Children(fragment, "traf"))
        {
            ReadOnlySpan<byte> traf = Body(fragment[part]);
            ReadOnlySpan<byte> tfhd = Child(traf, "tfhd");
            uint flags = BinaryPrimitives.ReadUInt32BigEndian(tfhd) & 0xFFFFFF;
            int at = 4;
            if (U32(tfhd, ref at) != _trackId)
            {
                continue;
            }

            at += (flags & 0x1) != 0 ? 8 : 0;
            at += (flags & 0x2) != 0 ? 4 : 0;
            long duration = (flags & 0x8) != 0 ? U32(tfhd, ref at) : _defaultDuration;
            if (TryChild(traf, "tfdt", out ReadOnlySpan<byte> tfdt))
            {
                int position = 4;
                _nextDecode = tfdt[0] == 1 ? U64(tfdt, ref position) : U32(tfdt, ref position);
            }

            foreach (Range run in Children(traf, "trun"))
            {
                ReadRun(Body(traf[run]), duration);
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
