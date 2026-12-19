// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux recording's skip of the AAC encoder's start delay (<see cref="Mp4AudioPriming"/>) on movie boxes laid out as
/// mp4mux writes them: the audio track's edit list then starts the delay into its media and is shorter by it, the audio
/// track's and the movie's durations follow, and nothing else changes. Pure, so it runs on every leg.
/// </summary>
public sealed class Mp4AudioPrimingTests
{
    private const int Delay = GstAudioBranch.EncoderDelayFrames;
    private const int Rate = 48_000;
    private const uint MovieTimescale = 1000;

    /// <summary>1024 frames at 48 kHz in the movie's milliseconds, rounded: 21.33 ms.</summary>
    private const long DelayInMovieUnits = 21;

    [Fact]
    public void TheAudioEditStartsTheDelayIntoItsMediaAndIsShorterByIt_AndTheVideoIsUntouched()
    {
        byte[] moov = AudioMovie();
        byte[] video = TrackBytes(moov, 0);

        Mp4AudioPriming.Skip(moov, Delay, Rate);

        Assert.Equal(new[] { Edit(5021 - DelayInMovieUnits, Delay) }, Edits(moov, 1));
        Assert.Equal(5021 - DelayInMovieUnits, TrackDuration(moov, 1));
        Assert.Equal(video, TrackBytes(moov, 0));
        Assert.Equal(5000, MovieDuration(moov));
    }

    [Fact]
    public void AnAudioTrackLongerThanTheVideoAfterTheSkipStaysTheMoviesDuration()
    {
        byte[] moov = Movie(5100, Track("vide", 5000, 90_000, Edit(5000, 0)), Track("soun", 5100, Rate, Edit(5100, 0)));

        Mp4AudioPriming.Skip(moov, Delay, Rate);

        Assert.Equal(5100 - DelayInMovieUnits, MovieDuration(moov));
    }

    [Fact]
    public void AnEmptyFirstEditStaysAndTheEditPresentingMediaIsMoved()
    {
        byte[] moov = Movie(5040, Track("soun", 5040, Rate, Edit(40, -1), Edit(5000, 0)));

        Mp4AudioPriming.Skip(moov, Delay, Rate);

        Assert.Equal(new[] { Edit(40, -1), Edit(5000 - DelayInMovieUnits, Delay) }, Edits(moov, 0));
        Assert.Equal(5040 - DelayInMovieUnits, TrackDuration(moov, 0));
    }

    [Fact]
    public void TheDelayIsCountedInTheAudioMediasOwnTimescale()
    {
        byte[] moov = Movie(5021, Track("soun", 5021, 96_000, Edit(5021, 0)));

        Mp4AudioPriming.Skip(moov, Delay, Rate);

        Assert.Equal(new[] { Edit(5021 - DelayInMovieUnits, 2L * Delay) }, Edits(moov, 0));
    }

    [Fact]
    public void VersionOneBoxesKeepTheir64BitTimes()
    {
        byte[] moov = Movie(5021, true, Track("soun", 5021, Rate, Edit(5021, 0)));

        Mp4AudioPriming.Skip(moov, Delay, Rate);

        Assert.Equal(new[] { Edit(5021 - DelayInMovieUnits, Delay) }, Edits(moov, 0));
        Assert.Equal(5021 - DelayInMovieUnits, TrackDuration(moov, 0));
        Assert.Equal(5021 - DelayInMovieUnits, MovieDuration(moov));
    }

    [Fact]
    public void AnAudioEditShorterThanTheDelayEndsAtZero()
    {
        byte[] moov = Movie(10, Track("soun", 10, Rate, Edit(10, 0)));

        Mp4AudioPriming.Skip(moov, Delay, Rate);

        Assert.Equal(new[] { Edit(0, Delay) }, Edits(moov, 0));
        Assert.Equal(0, TrackDuration(moov, 0));
    }

    [Theory]
    [InlineData("vide", true, "The recording's MP4 has no audio track to skip the encoder's start delay in.")]
    [InlineData("soun", false, "The recording's MP4 audio track has no edit list (edts).")]
    public void AMovieWithoutAnAudioEditListIsRefused(string handler, bool edits, string message)
    {
        byte[] moov = Movie(5000, Track(handler, 5000, Rate, edits ? [Edit(5000, 0)] : []));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Mp4AudioPriming.Skip(moov, Delay, Rate));

        Assert.Equal(message, refused.Message);
    }

    [Fact]
    public void AnAudioEditListOfOnlyEmptyEditsIsRefused()
    {
        byte[] moov = Movie(5000, Track("soun", 5000, Rate, Edit(5000, -1)));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Mp4AudioPriming.Skip(moov, Delay, Rate));

        Assert.Equal("The recording's MP4 audio edit list presents no media.", refused.Message);
    }

    [Fact]
    public void TwoAudioTracksAreRefused()
    {
        byte[] moov = Movie(5000, Track("soun", 5000, Rate, Edit(5000, 0)), Track("soun", 5000, Rate, Edit(5000, 0)));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Mp4AudioPriming.Skip(moov, Delay, Rate));

        Assert.Equal("The recording's MP4 has more than one audio track.", refused.Message);
    }

    [Fact]
    public void ABoxThatOverrunsItsParentIsRefused()
    {
        byte[] moov = Movie(5000, Track("soun", 5000, Rate, Edit(5000, 0)));
        BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(8), (uint)moov.Length);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Mp4AudioPriming.Skip(moov, Delay, Rate));

        Assert.Equal("The recording's MP4 has a truncated mvhd box.", refused.Message);
    }

    [Fact]
    public void ABufferThatIsNotAMovieBoxIsRefused()
    {
        byte[] box = Box("free", new byte[8]);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Mp4AudioPriming.Skip(box, Delay, Rate));

        Assert.Equal("The recording's MP4 movie header is not a moov box.", refused.Message);
    }

    /// <summary>Gets a movie as mp4mux writes a recording: a 5 s video track, then an audio track 21 ms longer, both edited from media time zero.</summary>
    /// <returns>The whole moov box.</returns>
    internal static byte[] AudioMovie() => Movie(5021, Track("vide", 5000, 90_000, Edit(5000, 0)), Track("soun", 5021, Rate, Edit(5021, 0)));

    /// <summary>Builds a box from its type and body.</summary>
    /// <param name="type">The four-character type.</param>
    /// <param name="body">The body.</param>
    /// <returns>The box, header included.</returns>
    internal static byte[] Box(string type, byte[] body)
    {
        byte[] box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    // Builds a moov box: its mvhd at the movie timescale, then the tracks, with version 0 or version 1 (64-bit) times.
    private static byte[] Movie(long movieDuration, params TrackSpec[] tracks) => Movie(movieDuration, false, tracks);

    private static byte[] Movie(long movieDuration, bool wide, params TrackSpec[] tracks)
    {
        byte[] mvhd = FullBox("mvhd", wide, wide ? 108 : 96);
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(8 + (wide ? 20 : 12)), MovieTimescale);
        WriteTime(mvhd.AsSpan(8 + (wide ? 24 : 16)), wide, movieDuration);
        return Box("moov", [.. mvhd, .. tracks.SelectMany(track => track.Build(wide))]);
    }

    private static TrackSpec Track(string handler, long duration, uint mediaTimescale, params EditEntry[] edits) => new(handler, duration, mediaTimescale, edits);

    private static EditEntry Edit(long duration, long mediaTime) => new(duration, mediaTime);

    private static ReadOnlyMemory<byte> Trak(byte[] moov, int track) =>
        Mp4Track.Boxes(Mp4Track.Boxes(moov)[0].Body).Where(box => string.Equals(box.Type, "trak", StringComparison.Ordinal)).ElementAt(track).Body;

    private static byte[] TrackBytes(byte[] moov, int track) => Trak(moov, track).ToArray();

    private static List<EditEntry> Edits(byte[] moov, int track)
    {
        ReadOnlySpan<byte> elst = Mp4Track.Child(Mp4Track.Child(Trak(moov, track), "edts")!.Value, "elst")!.Value.Span;
        bool wide = elst[0] == 1;
        int entry = wide ? 20 : 12;
        var edits = new List<EditEntry>();
        for (int index = 0; index < BinaryPrimitives.ReadUInt32BigEndian(elst[4..]); index++)
        {
            ReadOnlySpan<byte> at = elst[(8 + (index * entry))..];
            edits.Add(wide
                ? new EditEntry((long)BinaryPrimitives.ReadUInt64BigEndian(at), BinaryPrimitives.ReadInt64BigEndian(at[8..]))
                : new EditEntry(BinaryPrimitives.ReadUInt32BigEndian(at), BinaryPrimitives.ReadInt32BigEndian(at[4..])));
        }

        return edits;
    }

    private static long TrackDuration(byte[] moov, int track)
    {
        ReadOnlySpan<byte> tkhd = Mp4Track.Child(Trak(moov, track), "tkhd")!.Value.Span;
        return ReadTime(tkhd[(tkhd[0] == 1 ? 28 : 20)..], tkhd[0] == 1);
    }

    private static long MovieDuration(byte[] moov)
    {
        ReadOnlySpan<byte> mvhd = Mp4Track.Child(Mp4Track.Boxes(moov)[0].Body, "mvhd")!.Value.Span;
        return ReadTime(mvhd[(mvhd[0] == 1 ? 24 : 16)..], mvhd[0] == 1);
    }

    private static long ReadTime(ReadOnlySpan<byte> field, bool wide) => wide ? (long)BinaryPrimitives.ReadUInt64BigEndian(field) : BinaryPrimitives.ReadUInt32BigEndian(field);

    private static void WriteTime(Span<byte> field, bool wide, long time)
    {
        if (wide)
        {
            BinaryPrimitives.WriteUInt64BigEndian(field, (ulong)time);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(field, (uint)time);
        }
    }

    // A box of a body length, all zero but its version byte: 1 for 64-bit times.
    private static byte[] FullBox(string type, bool wide, int bodyLength)
    {
        byte[] body = new byte[bodyLength];
        body[0] = wide ? (byte)1 : (byte)0;
        return Box(type, body);
    }

    /// <summary>One edit: its duration in the movie timescale and the media time it starts at (-1 for an empty edit).</summary>
    /// <param name="Duration">The duration in the movie timescale.</param>
    /// <param name="MediaTime">The media time, or -1.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct EditEntry(long Duration, long MediaTime);

    /// <summary>One track as mp4mux lays it out: tkhd, edts when it has edits, then mdia with hdlr and mdhd.</summary>
    /// <param name="Handler">The handler type, "vide" or "soun".</param>
    /// <param name="Duration">The track's duration in the movie timescale.</param>
    /// <param name="MediaTimescale">The media's timescale.</param>
    /// <param name="Entries">The edit list's entries; none leaves the track without an edts box.</param>
    private sealed record TrackSpec(string Handler, long Duration, uint MediaTimescale, EditEntry[] Entries)
    {
        internal byte[] Build(bool wide)
        {
            byte[] tkhd = FullBox("tkhd", wide, wide ? 92 : 80);
            WriteTime(tkhd.AsSpan(8 + (wide ? 28 : 20)), wide, Duration);
            byte[] hdlr = FullBox("hdlr", false, 25);
            Encoding.ASCII.GetBytes(Handler).CopyTo(hdlr, 8 + 8);
            byte[] mdhd = FullBox("mdhd", wide, wide ? 32 : 20);
            BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(8 + (wide ? 20 : 12)), MediaTimescale);
            WriteTime(mdhd.AsSpan(8 + (wide ? 24 : 16)), wide, Duration * MediaTimescale / MovieTimescale);
            var children = new List<byte[]> { tkhd };
            if (Entries.Length > 0)
            {
                int entry = wide ? 20 : 12;
                byte[] elst = FullBox("elst", wide, 8 + (Entries.Length * entry));
                BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(8 + 4), (uint)Entries.Length);
                for (int index = 0; index < Entries.Length; index++)
                {
                    Span<byte> at = elst.AsSpan(8 + 8 + (index * entry));
                    WriteTime(at, wide, Entries[index].Duration);
                    if (wide)
                    {
                        BinaryPrimitives.WriteInt64BigEndian(at[8..], Entries[index].MediaTime);
                    }
                    else
                    {
                        BinaryPrimitives.WriteInt32BigEndian(at[4..], (int)Entries[index].MediaTime);
                    }

                    BinaryPrimitives.WriteUInt32BigEndian(at[(wide ? 16 : 8)..], 0x0001_0000);
                }

                children.Add(Box("edts", elst));
            }

            children.Add(Box("mdia", [.. hdlr, .. mdhd]));
            return Box("trak", [.. children.SelectMany(child => child)]);
        }
    }
}
