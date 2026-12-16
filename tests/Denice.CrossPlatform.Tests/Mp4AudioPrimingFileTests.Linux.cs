// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.CrossPlatform.Linux.Posix;
using Denice.TestHelpers;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The skip of the AAC encoder's start delay (<see cref="Mp4AudioPriming"/>) on a real file, through the read-write
/// descriptor the recording creates (<see cref="LinuxPosixVariant.CreateRecordingFile"/>): the movie box after the media
/// data is edited in place, as the in-memory edit does (<see cref="Mp4AudioPrimingTests"/>), and every other byte and the
/// file's length stay. Not hardware tests: they run on every Linux leg.
/// </summary>
public sealed class Mp4AudioPrimingFileTests
{
    [Fact]
    public void TheMovieBoxAfterTheMediaIsEditedInPlaceAndTheRestOfTheFileStays()
    {
        byte[] moov = Mp4AudioPrimingTests.AudioMovie();
        byte[] edited = [.. moov];
        Mp4AudioPriming.Skip(edited, GstAudioBranch.EncoderDelayFrames, 48_000);
        byte[] ftyp = Mp4AudioPrimingTests.Box("ftyp", Encoding.ASCII.GetBytes("isomiso2"));
        byte[] mdat = Mp4AudioPrimingTests.Box("mdat", [1, 2, 3, 4, 5, 6, 7]);

        byte[] expected = [.. ftyp, .. mdat, .. edited];

        byte[] written = InRecordingFile([.. ftyp, .. mdat, .. moov], file => Mp4AudioPriming.Skip(file, GstAudioBranch.EncoderDelayFrames, 48_000));

        Assert.Equal(expected, written);
        Assert.NotEqual(moov, edited);
    }

    [Fact]
    public void AFileWithoutAMovieBoxIsRefusedAndLeftAsItWas()
    {
        byte[] content = [.. Mp4AudioPrimingTests.Box("ftyp", Encoding.ASCII.GetBytes("isomiso2")), .. Mp4AudioPrimingTests.Box("mdat", [1, 2, 3])];
        InvalidOperationException? refused = null;

        byte[] written = InRecordingFile(content, file => refused = Assert.Throws<InvalidOperationException>(() => Mp4AudioPriming.Skip(file, GstAudioBranch.EncoderDelayFrames, 48_000)));

        Assert.Equal("The recording's MP4 has no movie header to skip the audio encoder's start delay in.", refused!.Message);
        Assert.Equal(content, written);
    }

    // Writes the content to a new recording file in a fresh directory on the real file system (the descriptor is opened
    // by the kernel, not the test layer), runs the step on its descriptor, then reads it back.
    private static byte[] InRecordingFile(byte[] content, Action<SafeFileHandle> step)
    {
        using TestLayer t = TestLookup.BeginReal();
        string directory = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-mp4-priming-");
        try
        {
            using SafeFileHandle file = LinuxPosixVariant.CreateRecordingFile(Path.Combine(directory, "recording.mp4"));
            RandomAccess.Write(file, content, 0);
            step(file);
            byte[] written = new byte[RandomAccess.GetLength(file)];
            Assert.Equal(written.Length, RandomAccess.Read(file, written, 0));
            return written;
        }
        finally
        {
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(directory, recursive: true);
        }
    }
}
