// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// One track of an MP4 file, read from its moov box: the handler, media duration and first edit. The desktop recording
/// fixtures read their own artifacts with it on every OS.
/// </summary>
internal sealed record Mp4Track(string Handler, int Width, int Height, double DurationSeconds, bool StartsWithEmptyEdit, double FirstMediaSeconds)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Handler} {Width}x{Height} {DurationSeconds:F3} s, empty first edit {StartsWithEmptyEdit}, media start {FirstMediaSeconds:F3} s");

    /// <summary>Reads every track of a complete MP4 file.</summary>
    /// <param name="file">The file's bytes.</param>
    /// <returns>The tracks in file order.</returns>
    internal static IReadOnlyList<Mp4Track> Read(byte[] file)
    {
        ReadOnlyMemory<byte> moov = Child(file, "moov") ?? throw new InvalidDataException("The MP4 has no moov box.");
        var tracks = new List<Mp4Track>();
        foreach (Mp4Box box in Boxes(moov))
        {
            if (!string.Equals(box.Type, "trak", StringComparison.Ordinal))
            {
                continue;
            }

            ReadOnlyMemory<byte> trak = box.Body;

            // The track header ends with its presentation width and height in 16.16 fixed point.
            ReadOnlySpan<byte> tkhd = (Child(trak, "tkhd") ?? throw new InvalidDataException("An MP4 track has no header.")).Span;
            int width = (int)(BinaryPrimitives.ReadUInt32BigEndian(tkhd[^8..]) >> 16);
            int height = (int)(BinaryPrimitives.ReadUInt32BigEndian(tkhd[^4..]) >> 16);
            ReadOnlyMemory<byte> mdia = Child(trak, "mdia") ?? throw new InvalidDataException("An MP4 track has no mdia box.");
            ReadOnlySpan<byte> hdlr = (Child(mdia, "hdlr") ?? throw new InvalidDataException("An MP4 track has no handler.")).Span;
            ReadOnlySpan<byte> mdhd = (Child(mdia, "mdhd") ?? throw new InvalidDataException("An MP4 track has no media header.")).Span;
            bool longTimes = mdhd[0] == 1;
            uint timescale = BinaryPrimitives.ReadUInt32BigEndian(mdhd[(longTimes ? 20 : 12)..]);
            ulong duration = longTimes ? BinaryPrimitives.ReadUInt64BigEndian(mdhd[24..]) : BinaryPrimitives.ReadUInt32BigEndian(mdhd[16..]);
            bool emptyEdit = false;
            long firstMedia = 0;
            if (Child(trak, "edts") is { } edts && Child(edts, "elst") is { } elstBox)
            {
                ReadOnlySpan<byte> elst = elstBox.Span;
                bool longEntries = elst[0] == 1;
                uint entries = BinaryPrimitives.ReadUInt32BigEndian(elst[4..]);
                if (entries > 0)
                {
                    // The movie-timescale segment duration comes first, then the media start; -1 is an empty edit.
                    firstMedia = longEntries ? BinaryPrimitives.ReadInt64BigEndian(elst[16..]) : BinaryPrimitives.ReadInt32BigEndian(elst[12..]);
                    emptyEdit = firstMedia == -1;
                }
            }

            string handler = Encoding.ASCII.GetString(hdlr.Slice(8, 4));
            tracks.Add(new Mp4Track(handler, width, height, duration / (double)timescale, emptyEdit, emptyEdit ? 0 : firstMedia / (double)timescale));
        }

        return tracks;
    }

    /// <summary>Gets the body of a box's first child of a type.</summary>
    /// <param name="parent">The box's body.</param>
    /// <param name="type">The child's four-character type.</param>
    /// <returns>The child's body, or null when it has none.</returns>
    internal static ReadOnlyMemory<byte>? Child(ReadOnlyMemory<byte> parent, string type)
    {
        foreach (Mp4Box box in Boxes(parent))
        {
            if (string.Equals(box.Type, type, StringComparison.Ordinal))
            {
                return box.Body;
            }
        }

        return null;
    }

    /// <summary>Reads the boxes one after another in a file or a box's body.</summary>
    /// <param name="data">The file or the body.</param>
    /// <returns>The boxes in order.</returns>
    internal static List<Mp4Box> Boxes(ReadOnlyMemory<byte> data)
    {
        var boxes = new List<Mp4Box>();
        int offset = 0;
        while (offset + 8 <= data.Length)
        {
            ReadOnlySpan<byte> header = data.Span[offset..];
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            string type = Encoding.ASCII.GetString(header.Slice(4, 4));
            int headerLength = 8;
            if (size == 1)
            {
                size = checked((long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]));
                headerLength = 16;
            }
            else if (size == 0)
            {
                size = data.Length - offset;
            }

            if (size < headerLength || offset + size > data.Length)
            {
                throw new InvalidDataException("The MP4 has a truncated " + type + " box.");
            }

            boxes.Add(new Mp4Box(type, data.Slice(offset + headerLength, (int)size - headerLength)));
            offset += (int)size;
        }

        return boxes;
    }
}
