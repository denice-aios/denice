// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Denice.CrossPlatform.Recording;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The pure pieces of the Windows browser audio (production-audio-core), on every target: the WAVEFORMATEX reader and
/// writer, the PE32+ import table read from a synthetic image, and the AAC track's packet, silence and PCM conversion
/// over the shared timeline planner. On Windows they are the library's own; elsewhere the test project compiles the same
/// source.
/// </summary>
[SuppressMessage("Security", "S6640", Justification = "The recorded-audio tests hand planar float channels as native pointers, as the mixer does.")]
public sealed unsafe class WindowsAudioPureTests
{
    [Fact]
    public void ExtensibleFloatStereoFormatRoundTripsThroughItsBytes()
    {
        byte[] bytes = new byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(bytes, 48000, 2, 32, floating: true);

        Assert.Equal(0xFFFE, BinaryPrimitives.ReadUInt16LittleEndian(bytes));
        Assert.Equal(48000u * 8, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
        Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(12)));
        Assert.Equal(22, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(16)));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20)));
        Assert.Equal(new Guid("00000003-0000-0010-8000-00aa00389b71"), new Guid(bytes.AsSpan(24, 16)));
        Assert.Equal(new WaveFormat(0xFFFE, 2, 48000, 32, true), WaveFormat.Read(bytes));
        Assert.True(WaveFormat.Read(bytes).IsMixable(48000));
        Assert.Equal("format tag 0xfffe, 48000 Hz, 2 ch, 32 bit, float=True", WaveFormat.Read(bytes).Describe());
    }

    [Fact]
    public void ExtensiblePcmMonoFormatUsesTheCentreChannelAndPcmSubFormat()
    {
        byte[] bytes = new byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(bytes, 48000, 1, 16, floating: false);

        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20)));
        Assert.Equal(new Guid("00000001-0000-0010-8000-00aa00389b71"), new Guid(bytes.AsSpan(24, 16)));
        Assert.Equal(new WaveFormat(0xFFFE, 1, 48000, 16, false), WaveFormat.Read(bytes));
    }

    [Theory]
    [InlineData(1, 2, 48000, 16, true)]
    [InlineData(3, 2, 48000, 32, true)]
    [InlineData(3, 8, 48000, 32, true)]
    [InlineData(3, 2, 44100, 32, false)]
    [InlineData(1, 2, 48000, 24, false)]
    [InlineData(3, 2, 48000, 64, false)]
    [InlineData(1, 0, 48000, 16, false)]
    [InlineData(1, 9, 48000, 16, false)]
    [InlineData(1, 2, 48000, 32, false)]
    public void OnlyFortyEightKilohertzFloat32OrPcm16IsMixable(int tag, int channels, int rate, int bits, bool mixable)
    {
        byte[] bytes = new byte[WaveFormat.BaseSize];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)tag);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)rate);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), (ushort)bits);

        WaveFormat format = WaveFormat.Read(bytes);

        Assert.Equal(tag == 3, format.Floating);
        Assert.Equal(mixable, format.IsMixable(48000));
    }

    [Fact]
    public void FormatSizeFollowsTheTag()
    {
        Assert.Equal(WaveFormat.ExtensibleSize, WaveFormat.SizeOf(0xFFFE));
        Assert.Equal(WaveFormat.BaseSize, WaveFormat.SizeOf(1));
        Assert.Equal(WaveFormat.BaseSize, WaveFormat.SizeOf(3));
    }

    [Fact]
    public void ImportTableNamesOrdinaryAndDelayImportsByNameAndOrdinal()
    {
        byte[] image = SyntheticImage.Build();

        PeImportTable table = PeImportTable.Read(image);

        Assert.Equal((uint)image.Length, table.ImageSize);
        Assert.Equal(SyntheticImage.WaveOutOpenSlot, table.Slot("winmm.dll!waveOutOpen"));
        Assert.Equal(SyntheticImage.WaveOutOpenSlot + 8, table.Slot("winmm.dll!waveOutWrite"));
        Assert.Equal(SyntheticImage.CoCreateInstanceSlot, table.Slot("delay:ole32.dll!CoCreateInstance"));
        Assert.Equal(SyntheticImage.CoCreateInstanceSlot + 8, table.Slot("delay:mmdevapi.dll!#17"));
        Assert.Equal(SyntheticImage.BoundOnlySlot, table.Slot("kernel32.dll!GetModuleHandleW"));

        // Keys are case-insensitive, as Windows module names are; an absent import has no slot.
        Assert.Equal(SyntheticImage.CoCreateInstanceSlot, table.Slot("DELAY:OLE32.DLL!CoCreateInstance"));
        Assert.Equal(-1, table.Slot("winmm.dll!waveOutClose"));
        Assert.Equal(-1, table.Slot("ole32.dll!CoCreateInstance"));
        Assert.Equal(5, table.Keys.Count());
    }

    [Fact]
    public void AnAddressInsideTheImageIsAnUnresolvedThunk()
    {
        PeImportTable table = PeImportTable.Read(SyntheticImage.Build());
        nint imageBase = 0x10000;

        Assert.True(table.IsInside(imageBase, imageBase));
        Assert.True(table.IsInside(imageBase, imageBase + (nint)table.ImageSize - 1));
        Assert.False(table.IsInside(imageBase, imageBase + (nint)table.ImageSize));
        Assert.False(table.IsInside(imageBase, imageBase - 1));
    }

    [Fact]
    public void AnImageWithoutImportDirectoriesHasNoSlots()
    {
        byte[] image = SyntheticImage.Build(withImports: false);

        Assert.Empty(PeImportTable.Read(image).Keys);
    }

    [Fact]
    public void ANonPeOrPe32ImageIsRefused()
    {
        byte[] notPe = new byte[0x200];
        Assert.Equal("The module is not a PE image.", Assert.Throws<InvalidOperationException>(() => PeImportTable.Read(notPe)).Message);

        byte[] pe32 = SyntheticImage.Build();
        BinaryPrimitives.WriteUInt16LittleEndian(pe32.AsSpan(SyntheticImage.Headers + 24), 0x10B);
        Assert.Equal("The module is not a PE32+ image.", Assert.Throws<InvalidOperationException>(() => PeImportTable.Read(pe32)).Message);
    }

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(1f, 32767)]
    [InlineData(-1f, -32767)]
    [InlineData(2f, 32767)]
    [InlineData(-2f, -32767)]
    [InlineData(0.5f, 16384)]
    public void FloatSamplesBecomeClampedPcm16(float sample, short expected)
    {
        Assert.Equal(expected, WindowsRecordedAudio.ToPcm16(sample));
    }

    [Fact]
    public void PlanarChannelsInterleaveIntoStereoPcm()
    {
        float[] left = [0.5f, -0.5f, 1f];
        float[] right = [0.25f, 0f, -1f];
        fixed (float* l = left)
        {
            fixed (float* r = right)
            {
                nint* planes = stackalloc nint[2] { (nint)l, (nint)r };
                Assert.Equal(new short[] { 16384, 8192, -16384, 0, 32767, -32767 }, WindowsRecordedAudio.Interleave((nint)planes, 3));
            }
        }
    }

    [Fact]
    public void APacketAfterAGapIsWrittenAfterSilenceUpToItsPosition()
    {
        var writes = new List<(int Frames, long Position, bool Silent)>();
        var track = WindowsRecordedAudio.Create((samples, frames, position) => writes.Add((frames, position, samples.Take(frames * 2).All(sample => sample == 0))));

        // Far beyond one drain's eight blocks: the packet still lands at its position after all the silence before it.
        Append(track, frames: 480, position: 10_000, level: 0.5f);

        // 10,000 frames of silence: nine full 1024-frame blocks and one of 784, then the packet.
        Assert.Equal(11, writes.Count);
        Assert.All(writes.Take(10), write => Assert.True(write.Silent));
        Assert.Equal(Enumerable.Range(0, 10).Select(block => (long)block * AudioWritePlanner.SilenceBlockFrames), writes.Take(10).Select(write => write.Position));
        Assert.Equal(10_000 - (9 * AudioWritePlanner.SilenceBlockFrames), writes[9].Frames);
        Assert.Equal((480, 10_000L, false), writes[10]);
        Assert.Equal(10_480, track.WrittenPosition);
    }

    [Fact]
    public void ContiguousPacketsAreWrittenWithoutSilence()
    {
        var writes = new List<(int Frames, long Position)>();
        var track = WindowsRecordedAudio.Create((_, frames, position) => writes.Add((frames, position)));

        Append(track, 480, 0, 0.25f);
        Append(track, 480, 480, 0.25f);

        Assert.Equal([(480, 0L), (480, 480L)], writes);
    }

    [Fact]
    public void APacketOverlappingWrittenSamplesIsAnIOException()
    {
        var track = WindowsRecordedAudio.Create((_, _, _) => { });
        Append(track, 480, 0, 0.25f);

        IOException overlap = Assert.Throws<IOException>(() => Append(track, 480, 240, 0.25f));
        Assert.Equal("Captured audio overlaps samples already submitted to the encoder.", overlap.Message);
    }

    [Theory]
    [InlineData(1, 48000)]
    [InlineData(2, 44100)]
    public void OnlyTheMixersFortyEightKilohertzStereoIsRecorded(int channels, int rate)
    {
        var track = WindowsRecordedAudio.Create((_, _, _) => { });
        float[] samples = new float[480];
        fixed (float* data = samples)
        {
            nint* planes = stackalloc nint[2] { (nint)data, (nint)data };
            IOException refusal = Assert.Throws<IOException>(() => track.Append((nint)planes, channels, 480, rate, 0));
            Assert.Equal("Recording audio requires the configured 48 kHz stereo browser output.", refusal.Message);
        }
    }

    [Fact]
    public void InactiveTimeIsSilenceBoundedPerCallAndCompletedAtFinish()
    {
        long silent = 0;
        int calls = 0;
        var track = WindowsRecordedAudio.Create((samples, frames, _) =>
        {
            calls++;
            silent += frames;
            Assert.All(samples.Take(frames * 2), sample => Assert.Equal(0, sample));
        });

        // One video slot's worth of silence at a time, at most eight 1024-frame blocks per call.
        track.AdvanceSilenceTo(800);
        Assert.Equal(800, silent);
        track.AdvanceSilenceTo(48000);
        Assert.Equal(800 + (8 * AudioWritePlanner.SilenceBlockFrames), track.WrittenPosition);

        track.Finish();
        Assert.Equal(48000, track.WrittenPosition);
        Assert.Equal(48000, silent);
        Assert.True(calls > 9);

        // A target behind what is written changes nothing.
        track.AdvanceSilenceTo(100);
        Assert.Equal(48000, track.WrittenPosition);
    }

    [Fact]
    public void TheTrackNeedsAWriter()
    {
        Assert.Throws<ArgumentNullException>(() => WindowsRecordedAudio.Create(null!));
    }

    private static void Append(WindowsRecordedAudio track, int frames, long position, float level)
    {
        float[] samples = Enumerable.Repeat(level, frames).ToArray();
        fixed (float* data = samples)
        {
            nint* planes = stackalloc nint[2] { (nint)data, (nint)data };
            track.Append((nint)planes, 2, frames, RecordingAudioTimeline.SampleRate, position);
        }
    }

    /// <summary>A minimal PE32+ image: one ordinary import descriptor, one bound-only descriptor, one delay descriptor.</summary>
    private static class SyntheticImage
    {
        internal const int Headers = 0x80;
        internal const long WaveOutOpenSlot = 0x600;
        internal const long BoundOnlySlot = 0x700;
        internal const long CoCreateInstanceSlot = 0x800;
        private const int Size = 0x1000;

        internal static byte[] Build(bool withImports = true)
        {
            byte[] image = new byte[Size];
            Span<byte> span = image;
            BinaryPrimitives.WriteUInt16LittleEndian(span, 0x5A4D);
            BinaryPrimitives.WriteInt32LittleEndian(span[0x3C..], Headers);
            BinaryPrimitives.WriteUInt32LittleEndian(span[Headers..], 0x4550);
            BinaryPrimitives.WriteUInt16LittleEndian(span[(Headers + 24)..], 0x20B);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(Headers + 24 + 56)..], Size);
            if (!withImports)
            {
                return image;
            }

            int directories = Headers + 24 + 112;
            BinaryPrimitives.WriteUInt32LittleEndian(span[(directories + 8)..], 0x300);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(directories + (13 * 8))..], 0x380);

            // Import descriptors at 0x300: winmm.dll by name through its lookup table; kernel32.dll with only a bound
            // address table (OriginalFirstThunk 0); then the terminator.
            Descriptor(span, 0x300, names: 0x400, dll: 0x900, addresses: (uint)WaveOutOpenSlot);
            Descriptor(span, 0x314, names: 0, dll: 0x910, addresses: (uint)BoundOnlySlot);
            Thunks(span, 0x400, HintName(span, 0xA00, "waveOutOpen"), HintName(span, 0xA20, "waveOutWrite"));
            Thunks(span, (int)WaveOutOpenSlot, 0, 0);
            Thunks(span, (int)BoundOnlySlot, HintName(span, 0xA40, "GetModuleHandleW"));
            Text(span, 0x900, "winmm.dll");
            Text(span, 0x910, "kernel32.dll");

            // Delay descriptor at 0x380: ole32.dll by name, then MMDevAPI's ordinal 17 under the same module record.
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x380 + 4)..], 0x920);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x380 + 12)..], (uint)CoCreateInstanceSlot);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x380 + 16)..], 0x480);
            Thunks(span, 0x480, HintName(span, 0xA60, "CoCreateInstance"));
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x3A0 + 4)..], 0x930);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x3A0 + 12)..], (uint)CoCreateInstanceSlot + 8);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x3A0 + 16)..], 0x4C0);
            Thunks(span, 0x4C0, (1UL << 63) | 17);
            Text(span, 0x920, "ole32.dll");
            Text(span, 0x930, "mmdevapi.dll");
            return image;
        }

        private static void Descriptor(Span<byte> image, int at, uint names, uint dll, uint addresses)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image[at..], names);
            BinaryPrimitives.WriteUInt32LittleEndian(image[(at + 12)..], dll);
            BinaryPrimitives.WriteUInt32LittleEndian(image[(at + 16)..], addresses);
        }

        private static void Thunks(Span<byte> image, int at, params ulong[] thunks)
        {
            for (int index = 0; index < thunks.Length; index++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(image[(at + (index * 8))..], thunks[index]);
            }
        }

        private static ulong HintName(Span<byte> image, int at, string name)
        {
            Text(image, at + 2, name);
            return (ulong)at;
        }

        private static void Text(Span<byte> image, int at, string text) => Encoding.ASCII.GetBytes(text).CopyTo(image[at..]);
    }
}
