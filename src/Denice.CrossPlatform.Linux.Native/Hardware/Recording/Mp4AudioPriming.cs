// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// Skips an AAC encoder's start delay in a finished MP4 the way Apple's AAC files signal it (Technical Note TN2258, "AAC
/// Audio - Encoder Delay and Synchronization"), which AVFoundation writes into the macOS recordings: the audio track's
/// edit list starts that many frames into its media, so players present the first input sample at movie time zero. mp4mux writes
/// every track's edit list from media time zero and cannot be told about the delay, so the recording's audio would
/// otherwise come one encoder delay late against its picture. Only the audio track's first presented edit, its track
/// duration and the movie's duration change, each in place: the file keeps its size and every other byte. A player that
/// ignores edit lists plays the file as before.
/// </summary>
internal static class Mp4AudioPriming
{
    private const int BoxHeader = 8;
    private const int LargeBoxHeader = 16;
    private const long EmptyEdit = -1;

    /// <summary>Skips the audio track's encoder delay in a finished MP4 file, through its open read-write descriptor.</summary>
    /// <param name="file">The finished MP4, open for reading and writing.</param>
    /// <param name="frames">The encoder's delay in audio frames.</param>
    /// <param name="sampleRate">The audio rate the frames count at.</param>
    /// <exception cref="InvalidOperationException">The file has no movie header, no audio track or no audio edit list.</exception>
    internal static void Skip(SafeFileHandle file, int frames, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(file);
        long length = RandomAccess.GetLength(file);
        long offset = 0;
        Span<byte> header = stackalloc byte[LargeBoxHeader];
        while (offset + BoxHeader <= length)
        {
            int read = RandomAccess.Read(file, header, offset);
            if (read < BoxHeader)
            {
                break;
            }

            Box box = Box.At(header[..read], 0, length - offset);
            if (box.Is("moov"))
            {
                byte[] moov = new byte[checked((int)box.Size)];
                if (RandomAccess.Read(file, moov, offset) != moov.Length)
                {
                    throw new InvalidOperationException("The recording's MP4 movie header could not be read whole.");
                }

                Skip(moov, frames, sampleRate);
                RandomAccess.Write(file, moov, offset);
                return;
            }

            offset += box.Size;
        }

        throw new InvalidOperationException("The recording's MP4 has no movie header to skip the audio encoder's start delay in.");
    }

    /// <summary>Skips the audio track's encoder delay in an MP4 movie box held in memory.</summary>
    /// <param name="moov">The whole moov box, header included.</param>
    /// <param name="frames">The encoder's delay in audio frames.</param>
    /// <param name="sampleRate">The audio rate the frames count at.</param>
    /// <exception cref="InvalidOperationException">The box has no movie header, no audio track or no audio edit list.</exception>
    internal static void Skip(Span<byte> moov, int frames, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        Box movie = Box.At(moov, 0, moov.Length);
        if (!movie.Is("moov"))
        {
            throw new InvalidOperationException("The recording's MP4 movie header is not a moov box.");
        }

        Box mvhd = Child(moov, movie, "mvhd") ?? throw new InvalidOperationException("The recording's MP4 has no movie header (mvhd).");
        Span<byte> movieHeader = Body(moov, mvhd);
        bool longMovieTimes = movieHeader[0] == 1;
        long movieTimescale = BinaryPrimitives.ReadUInt32BigEndian(movieHeader[(longMovieTimes ? 20 : 12)..]);
        bool audioFound = false;
        long longestTrack = 0;
        foreach (Box trak in Children(moov, movie))
        {
            if (!trak.Is("trak"))
            {
                continue;
            }

            Box tkhd = Child(moov, trak, "tkhd") ?? throw new InvalidOperationException("An MP4 track has no track header (tkhd).");
            Span<byte> trackHeader = Body(moov, tkhd);
            bool longTrackTimes = trackHeader[0] == 1;
            Span<byte> trackDuration = trackHeader[(longTrackTimes ? 28 : 20)..];
            if (IsAudio(moov, trak, out long mediaTimescale))
            {
                if (audioFound)
                {
                    throw new InvalidOperationException("The recording's MP4 has more than one audio track.");
                }

                audioFound = true;
                long movieUnits = Scale(frames, movieTimescale, sampleRate);
                SkipFirstEdit(moov, trak, Scale(frames, mediaTimescale, sampleRate), movieUnits);
                WriteDuration(trackDuration, longTrackTimes, ReadDuration(trackDuration, longTrackTimes) - movieUnits);
            }

            longestTrack = Math.Max(longestTrack, ReadDuration(trackDuration, longTrackTimes));
        }

        if (!audioFound)
        {
            throw new InvalidOperationException("The recording's MP4 has no audio track to skip the encoder's start delay in.");
        }

        WriteDuration(movieHeader[(longMovieTimes ? 24 : 16)..], longMovieTimes, longestTrack);
    }

    // Moves the first edit that presents media forward by the delay and shortens it by the same time.
    private static void SkipFirstEdit(Span<byte> moov, Box trak, long mediaUnits, long movieUnits)
    {
        Box edts = Child(moov, trak, "edts") ?? throw new InvalidOperationException("The recording's MP4 audio track has no edit list (edts).");
        Box elst = Child(moov, edts, "elst") ?? throw new InvalidOperationException("The recording's MP4 audio track has no edit list (elst).");
        Span<byte> edits = Body(moov, elst);
        bool longEntries = edits[0] == 1;
        int entrySize = longEntries ? 20 : 12;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(edits[4..]);
        for (int entry = 0; entry < count; entry++)
        {
            Span<byte> edit = edits.Slice(8 + (entry * entrySize), entrySize);
            long mediaTime = longEntries ? BinaryPrimitives.ReadInt64BigEndian(edit[8..]) : BinaryPrimitives.ReadInt32BigEndian(edit[4..]);
            if (mediaTime == EmptyEdit)
            {
                continue;
            }

            WriteDuration(edit, longEntries, ReadDuration(edit, longEntries) - movieUnits);
            if (longEntries)
            {
                BinaryPrimitives.WriteInt64BigEndian(edit[8..], mediaTime + mediaUnits);
            }
            else
            {
                BinaryPrimitives.WriteInt32BigEndian(edit[4..], checked((int)(mediaTime + mediaUnits)));
            }

            return;
        }

        throw new InvalidOperationException("The recording's MP4 audio edit list presents no media.");
    }

    private static bool IsAudio(Span<byte> moov, Box trak, out long mediaTimescale)
    {
        mediaTimescale = 0;
        Box mdia = Child(moov, trak, "mdia") ?? throw new InvalidOperationException("An MP4 track has no media box (mdia).");
        Box hdlr = Child(moov, mdia, "hdlr") ?? throw new InvalidOperationException("An MP4 track has no handler (hdlr).");
        if (!string.Equals(Encoding.ASCII.GetString(Body(moov, hdlr).Slice(8, 4)), "soun", StringComparison.Ordinal))
        {
            return false;
        }

        Box mdhd = Child(moov, mdia, "mdhd") ?? throw new InvalidOperationException("The recording's MP4 audio track has no media header (mdhd).");
        Span<byte> mediaHeader = Body(moov, mdhd);
        mediaTimescale = BinaryPrimitives.ReadUInt32BigEndian(mediaHeader[(mediaHeader[0] == 1 ? 20 : 12)..]);
        return true;
    }

    // The delay in another timescale, rounded to the nearest unit.
    private static long Scale(int frames, long timescale, int sampleRate) => ((frames * timescale) + (sampleRate / 2)) / sampleRate;

    // A duration field: 64-bit in a version 1 box, else 32-bit.
    private static long ReadDuration(Span<byte> field, bool wide) =>
        wide ? checked((long)BinaryPrimitives.ReadUInt64BigEndian(field)) : BinaryPrimitives.ReadUInt32BigEndian(field);

    // Writes a duration field, never below zero.
    private static void WriteDuration(Span<byte> field, bool wide, long duration)
    {
        long kept = Math.Max(0, duration);
        if (wide)
        {
            BinaryPrimitives.WriteUInt64BigEndian(field, (ulong)kept);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(field, checked((uint)kept));
        }
    }

    private static Span<byte> Body(Span<byte> moov, Box box) => moov.Slice(box.Start + box.HeaderLength, (int)box.Size - box.HeaderLength);

    private static Box? Child(Span<byte> moov, Box parent, string type)
    {
        foreach (Box box in Children(moov, parent))
        {
            if (box.Is(type))
            {
                return box;
            }
        }

        return null;
    }

    private static List<Box> Children(Span<byte> moov, Box parent)
    {
        var children = new List<Box>();
        int offset = parent.Start + parent.HeaderLength;
        int end = parent.Start + (int)parent.Size;
        while (offset + BoxHeader <= end)
        {
            Box box = Box.At(moov[offset..end], offset, end - offset);
            children.Add(box);
            offset += (int)box.Size;
        }

        return children;
    }

    /// <summary>One box: where it starts, its header's length, its whole size and its four-character type.</summary>
    /// <param name="Start">The box's offset in the buffer it was read from.</param>
    /// <param name="HeaderLength">8, or 16 with a 64-bit size.</param>
    /// <param name="Size">The whole box's size, header included.</param>
    /// <param name="Type">The four-character type.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Box(int Start, int HeaderLength, long Size, string Type)
    {
        /// <summary>Reads a box's header.</summary>
        /// <param name="header">The bytes from the box's start: its header at least.</param>
        /// <param name="start">The box's offset, kept in the result.</param>
        /// <param name="room">The bytes left in its parent from the box's start; a size of zero runs to there.</param>
        /// <returns>The box.</returns>
        /// <exception cref="InvalidOperationException">The box is truncated or overruns its parent.</exception>
        internal static Box At(ReadOnlySpan<byte> header, int start, long room)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            string type = Encoding.ASCII.GetString(header.Slice(4, 4));
            int headerLength = BoxHeader;
            if (size == 1)
            {
                size = checked((long)BinaryPrimitives.ReadUInt64BigEndian(header[BoxHeader..]));
                headerLength = LargeBoxHeader;
            }
            else if (size == 0)
            {
                size = room;
            }

            if (size < headerLength || size > room)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The recording's MP4 has a truncated {type} box."));
            }

            return new Box(start, headerLength, size, type);
        }

        /// <summary>Gets whether the box is of a type.</summary>
        /// <param name="type">The four-character type.</param>
        /// <returns>Whether it is.</returns>
        internal bool Is(string type) => string.Equals(Type, type, StringComparison.Ordinal);
    }
}
