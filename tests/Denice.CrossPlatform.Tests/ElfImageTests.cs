// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text;
using Denice.CrossPlatform.Linux.Browser;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The ELF reader behind the Linux browser-audio redirection, on a synthetic loaded image built in memory: program headers,
/// a dynamic section, JUMP_SLOT relocations for both architectures, a symbol table and a string table. Pure, so it runs on
/// every leg.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Builds a synthetic loaded ELF image in native memory.")]
public sealed unsafe class ElfImageTests : IDisposable
{
    private const int ImageBytes = 0x800;
    private const int Headers = 0x000;
    private const int Relro = 0x180;
    private const int Dynamic = 0x200;
    private const int Relocations = 0x400;
    private const int Symbols = 0x500;
    private const int Strings = 0x600;
    private readonly byte* _image = (byte*)NativeMemory.AllocZeroed(ImageBytes);

    private nint Bias => (nint)_image;

    /// <inheritdoc />
    public void Dispose() => NativeMemory.Free(_image);

    [Fact]
    public void ReadSegments_FindsTheDynamicSectionAndTheRelroRangeAtTheLoadBias()
    {
        WriteProgramHeaders();

        ElfImage.Segments segments = ElfImage.ReadSegments(Bias, Bias + Headers, 3);

        Assert.Equal(Bias + Dynamic, segments.Dynamic);
        Assert.Equal(Bias + Relro, segments.RelroStart);
        Assert.Equal(Bias + Relro + 0x100, segments.RelroEnd);
    }

    [Fact]
    public void ReadSegments_WithoutDynamicOrRelroSegments_ReportsZero()
    {
        WriteProgramHeader(0, 1, 0, 0x800);

        ElfImage.Segments segments = ElfImage.ReadSegments(Bias, Bias + Headers, 1);

        Assert.Equal(default, segments);
    }

    [Fact]
    public void ReadJumpSlots_NamesEveryX64AndArm64JumpSlotAndSkipsOtherRelocations()
    {
        WriteImage(relocatedSymbolTable: true);

        Dictionary<string, nint> slots = ElfImage.ReadJumpSlots(Bias, Bias + Dynamic);

        Assert.Equal(2, slots.Count);
        Assert.Equal(Bias + Relro, slots["dlsym"]);
        Assert.Equal(Bias + Relro + 8, slots["snd_pcm_open"]);
        Assert.False(slots.ContainsKey("relative"));
    }

    [Fact]
    public void ReadJumpSlots_ResolvesImageRelativeAndAlreadyRelocatedTableAddressesAlike()
    {
        WriteImage(relocatedSymbolTable: false);

        Dictionary<string, nint> slots = ElfImage.ReadJumpSlots(Bias, Bias + Dynamic);

        Assert.Equal(Bias + Relro, slots["dlsym"]);
    }

    [Fact]
    public void ReadJumpSlots_WithNoDynamicSectionOrNoTables_ReadsNothing()
    {
        Assert.Empty(ElfImage.ReadJumpSlots(Bias, 0));

        // A dynamic section with only DT_NULL names no tables.
        Assert.Empty(ElfImage.ReadJumpSlots(Bias, Bias + Dynamic));
    }

    [Fact]
    public void Text_ReadsATerminatedUtf8StringAndTreatsNullAsEmpty()
    {
        byte[] bytes = "pa_stream_new\0rest"u8.ToArray();
        fixed (byte* text = bytes)
        {
            Assert.Equal("pa_stream_new", ElfImage.Text((nint)text));
        }

        Assert.Equal(string.Empty, ElfImage.Text(0));
    }

    private void WriteProgramHeaders()
    {
        WriteProgramHeader(0, 1, 0, ImageBytes);
        WriteProgramHeader(1, ElfImage.DynamicSegment, Dynamic, 0x100);
        WriteProgramHeader(2, ElfImage.RelroSegment, Relro, 0x100);
    }

    private void WriteProgramHeader(int index, uint type, ulong address, ulong size)
    {
        byte* header = _image + Headers + (ElfImage.ProgramHeaderSize * index);
        *(uint*)header = type;
        *(ulong*)(header + 16) = address;
        *(ulong*)(header + 40) = size;
    }

    private void WriteImage(bool relocatedSymbolTable)
    {
        // Dynamic section: DT_JMPREL is image-relative (unrelocated), DT_SYMTAB either form, DT_STRTAB image-relative.
        long* dynamic = (long*)(_image + Dynamic);
        dynamic[0] = ElfImage.JumpRelocations;
        dynamic[1] = Relocations;
        dynamic[2] = ElfImage.JumpRelocationsSize;
        dynamic[3] = 3 * ElfImage.RelocationSize;
        dynamic[4] = ElfImage.SymbolTable;
        dynamic[5] = relocatedSymbolTable ? (long)(Bias + Symbols) : Symbols;
        dynamic[6] = ElfImage.StringTable;
        dynamic[7] = Strings;

        byte[] names = Encoding.UTF8.GetBytes("\0dlsym\0snd_pcm_open\0relative\0");
        names.CopyTo(new Span<byte>(_image + Strings, names.Length));
        WriteSymbol(1, 1);
        WriteSymbol(2, 7);
        WriteSymbol(3, 20);
        WriteRelocation(0, Relro, ElfImage.X64JumpSlot, 1);
        WriteRelocation(1, Relro + 8, ElfImage.Arm64JumpSlot, 2);
        WriteRelocation(2, Relro + 16, 8, 3);
    }

    private void WriteSymbol(int index, uint nameOffset) => *(uint*)(_image + Symbols + (ElfImage.SymbolSize * index)) = nameOffset;

    private void WriteRelocation(int index, ulong slot, uint type, uint symbol)
    {
        byte* relocation = _image + Relocations + (ElfImage.RelocationSize * index);
        *(ulong*)relocation = slot;
        *(ulong*)(relocation + 8) = ((ulong)symbol << 32) | type;
    }
}
