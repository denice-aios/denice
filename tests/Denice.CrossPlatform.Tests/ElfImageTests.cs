// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Text;
using Denice.CrossPlatform.Linux.Browser;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The ELF reader behind the Linux browser-audio redirection, on a synthetic loaded image built in an array at a made-up
/// load address: program headers, a dynamic section, JUMP_SLOT relocations for both architectures, a symbol table and a
/// string table. The reader sees it through the same view the loaded-image owner hands out. Pure, so it runs on every leg.
/// </summary>
public sealed class ElfImageTests
{
    private const int ImageBytes = 0x800;
    private const int Headers = 0x000;
    private const int Relro = 0x180;
    private const int Dynamic = 0x200;
    private const int Relocations = 0x400;
    private const int Symbols = 0x500;
    private const int Strings = 0x600;
    private static readonly nint Bias = unchecked((nint)0x7f00_0000_0000L);
    private readonly byte[] _image = new byte[ImageBytes];

    [Fact]
    public void ReadSegments_FindsTheDynamicSectionAndTheRelroRangeAtTheLoadBias()
    {
        WriteProgramHeaders();

        ElfImage.Segments segments = ElfImage.ReadSegments(View, Bias, Bias + Headers, 3);

        Assert.Equal(Bias + Dynamic, segments.Dynamic);
        Assert.Equal(Bias + Relro, segments.RelroStart);
        Assert.Equal(Bias + Relro + 0x100, segments.RelroEnd);
    }

    [Fact]
    public void ReadSegments_WithoutDynamicOrRelroSegments_ReportsZero()
    {
        WriteProgramHeader(0, 1, 0, 0x800);

        ElfImage.Segments segments = ElfImage.ReadSegments(View, Bias, Bias + Headers, 1);

        Assert.Equal(default, segments);
    }

    [Fact]
    public void ReadJumpSlots_NamesEveryX64AndArm64JumpSlotAndSkipsOtherRelocations()
    {
        WriteImage(relocatedSymbolTable: true);

        Dictionary<string, nint> slots = ElfImage.ReadJumpSlots(View, Bias, Bias + Dynamic);

        Assert.Equal(2, slots.Count);
        Assert.Equal(Bias + Relro, slots["dlsym"]);
        Assert.Equal(Bias + Relro + 8, slots["snd_pcm_open"]);
        Assert.False(slots.ContainsKey("relative"));
    }

    [Fact]
    public void ReadJumpSlots_ResolvesImageRelativeAndAlreadyRelocatedTableAddressesAlike()
    {
        WriteImage(relocatedSymbolTable: false);

        Dictionary<string, nint> slots = ElfImage.ReadJumpSlots(View, Bias, Bias + Dynamic);

        Assert.Equal(Bias + Relro, slots["dlsym"]);
    }

    [Fact]
    public void ReadJumpSlots_WithNoDynamicSectionOrNoTables_ReadsNothing()
    {
        Assert.Empty(ElfImage.ReadJumpSlots(View, Bias, 0));

        // A dynamic section with only DT_NULL names no tables.
        Assert.Empty(ElfImage.ReadJumpSlots(View, Bias, Bias + Dynamic));
    }

    [Fact]
    public void Text_ReadsATerminatedUtf8StringAndTreatsNullAsEmpty()
    {
        "pa_stream_new\0rest"u8.CopyTo(_image.AsSpan(Strings));

        Assert.Equal("pa_stream_new", ElfImage.Text(View, Bias + Strings));
        Assert.Equal(string.Empty, ElfImage.Text(View, 0));
    }

    // The image's bytes at their made-up addresses; an address outside the image fails the test, as it would fault.
    private ReadOnlySpan<byte> View(nint address, int length) => _image.AsSpan(checked((int)(address - Bias)), length);

    private void WriteProgramHeaders()
    {
        WriteProgramHeader(0, 1, 0, ImageBytes);
        WriteProgramHeader(1, ElfImage.DynamicSegment, Dynamic, 0x100);
        WriteProgramHeader(2, ElfImage.RelroSegment, Relro, 0x100);
    }

    private void WriteProgramHeader(int index, uint type, ulong address, ulong size)
    {
        Span<byte> header = _image.AsSpan(Headers + (ElfImage.ProgramHeaderSize * index), ElfImage.ProgramHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header, type);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], address);
        BinaryPrimitives.WriteUInt64LittleEndian(header[40..], size);
    }

    private void WriteImage(bool relocatedSymbolTable)
    {
        // Dynamic section: DT_JMPREL is image-relative (unrelocated), DT_SYMTAB either form, DT_STRTAB image-relative.
        long[] dynamic =
        [
            ElfImage.JumpRelocations, Relocations,
            ElfImage.JumpRelocationsSize, 3 * ElfImage.RelocationSize,
            ElfImage.SymbolTable, relocatedSymbolTable ? Bias + Symbols : Symbols,
            ElfImage.StringTable, Strings,
        ];
        for (int index = 0; index < dynamic.Length; index++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(_image.AsSpan(Dynamic + (index * sizeof(long))), dynamic[index]);
        }

        Encoding.UTF8.GetBytes("\0dlsym\0snd_pcm_open\0relative\0").CopyTo(_image.AsSpan(Strings));
        WriteSymbol(1, 1);
        WriteSymbol(2, 7);
        WriteSymbol(3, 20);
        WriteRelocation(0, Relro, ElfImage.X64JumpSlot, 1);
        WriteRelocation(1, Relro + 8, ElfImage.Arm64JumpSlot, 2);
        WriteRelocation(2, Relro + 16, 8, 3);
    }

    private void WriteSymbol(int index, uint nameOffset) =>
        BinaryPrimitives.WriteUInt32LittleEndian(_image.AsSpan(Symbols + (ElfImage.SymbolSize * index)), nameOffset);

    private void WriteRelocation(int index, ulong slot, uint type, uint symbol)
    {
        Span<byte> relocation = _image.AsSpan(Relocations + (ElfImage.RelocationSize * index), ElfImage.RelocationSize);
        BinaryPrimitives.WriteUInt64LittleEndian(relocation, slot);
        BinaryPrimitives.WriteUInt64LittleEndian(relocation[8..], ((ulong)symbol << 32) | type);
    }
}
