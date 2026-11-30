// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Reads one loaded 64-bit ELF image's structures, with no native call and no pointer: its program headers (the dynamic
/// segment and the GNU_RELRO range) and the JUMP_SLOT relocations named through its dynamic section's DT_JMPREL,
/// DT_PLTRELSZ, DT_SYMTAB and DT_STRTAB. The image is described by its load bias and program headers, exactly as
/// dl_iterate_phdr reports it, and its bytes are read through an <see cref="ImageMemory"/> view (the loaded-image owner's
/// in place, or a test's array).
/// </summary>
internal static class ElfImage
{
    /// <summary>R_X86_64_JUMP_SLOT.</summary>
    internal const uint X64JumpSlot = 7;

    /// <summary>R_AARCH64_JUMP_SLOT.</summary>
    internal const uint Arm64JumpSlot = 1026;

    /// <summary>The size of one Elf64_Phdr.</summary>
    internal const int ProgramHeaderSize = 56;

    /// <summary>The size of one Elf64_Dyn.</summary>
    internal const int DynamicEntrySize = 16;

    /// <summary>The size of one Elf64_Rela.</summary>
    internal const int RelocationSize = 24;

    /// <summary>The size of one Elf64_Sym.</summary>
    internal const int SymbolSize = 24;

    /// <summary>PT_DYNAMIC.</summary>
    internal const uint DynamicSegment = 2;

    /// <summary>PT_GNU_RELRO.</summary>
    internal const uint RelroSegment = 0x6474e552;

    /// <summary>DT_JMPREL.</summary>
    internal const long JumpRelocations = 23;

    /// <summary>DT_PLTRELSZ.</summary>
    internal const long JumpRelocationsSize = 2;

    /// <summary>DT_SYMTAB.</summary>
    internal const long SymbolTable = 6;

    /// <summary>DT_STRTAB.</summary>
    internal const long StringTable = 5;

    /// <summary>Views bytes of a loaded image at their address.</summary>
    /// <param name="address">The first byte.</param>
    /// <param name="length">The bytes viewed.</param>
    /// <returns>The view.</returns>
    internal delegate ReadOnlySpan<byte> ImageMemory(nint address, int length);

    /// <summary>Finds the dynamic segment and the GNU_RELRO range among an image's program headers.</summary>
    /// <param name="memory">The image's bytes in place.</param>
    /// <param name="bias">The image's load bias.</param>
    /// <param name="headers">The first Elf64_Phdr.</param>
    /// <param name="count">The number of program headers.</param>
    /// <returns>The dynamic section's address (zero when absent) and the GNU_RELRO range (zero when absent).</returns>
    internal static Segments ReadSegments(ImageMemory memory, nint bias, nint headers, int count)
    {
        ArgumentNullException.ThrowIfNull(memory);
        nint dynamic = 0;
        nint relroStart = 0;
        nint relroEnd = 0;
        ReadOnlySpan<byte> table = count == 0 ? default : memory(headers, ProgramHeaderSize * count);
        for (int index = 0; index < count; index++)
        {
            ReadOnlySpan<byte> header = table.Slice(ProgramHeaderSize * index, ProgramHeaderSize);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(header);
            nint address = bias + (nint)BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
            if (type == DynamicSegment)
            {
                dynamic = address;
            }
            else if (type == RelroSegment)
            {
                relroStart = address;
                relroEnd = address + (nint)BinaryPrimitives.ReadUInt64LittleEndian(header[40..]);
            }
        }

        return new Segments(dynamic, relroStart, relroEnd);
    }

    /// <summary>Reads every JUMP_SLOT relocation's symbol name and slot address.</summary>
    /// <param name="memory">The image's bytes in place.</param>
    /// <param name="bias">The image's load bias.</param>
    /// <param name="dynamic">The image's dynamic section, or zero.</param>
    /// <returns>Each imported name's slot address.</returns>
    internal static Dictionary<string, nint> ReadJumpSlots(ImageMemory memory, nint bias, nint dynamic)
    {
        ArgumentNullException.ThrowIfNull(memory);
        var slots = new Dictionary<string, nint>(StringComparer.Ordinal);
        if (dynamic == 0)
        {
            return slots;
        }

        Tables tables = ReadTables(memory, bias, dynamic);
        nint relocations = tables.Relocations;
        long relocationBytes = tables.RelocationBytes;
        nint symbols = tables.Symbols;
        nint strings = tables.Strings;
        if (relocations == 0 || symbols == 0 || strings == 0 || relocationBytes < RelocationSize)
        {
            return slots;
        }

        ReadOnlySpan<byte> table = memory(relocations, (int)(relocationBytes - (relocationBytes % RelocationSize)));
        for (int offset = 0; offset + RelocationSize <= table.Length; offset += RelocationSize)
        {
            ReadOnlySpan<byte> relocation = table.Slice(offset, RelocationSize);
            ulong info = BinaryPrimitives.ReadUInt64LittleEndian(relocation[8..]);
            uint type = (uint)info;
            if (type is not (X64JumpSlot or Arm64JumpSlot))
            {
                continue;
            }

            uint nameOffset = BinaryPrimitives.ReadUInt32LittleEndian(memory(symbols + (nint)((info >> 32) * SymbolSize), sizeof(uint)));
            string symbol = Text(memory, strings + (nint)nameOffset);
            if (symbol.Length > 0)
            {
                slots[symbol] = bias + (nint)BinaryPrimitives.ReadUInt64LittleEndian(relocation);
            }
        }

        return slots;
    }

    /// <summary>Reads a NUL-terminated UTF-8 string in place, one byte at a time so no byte past the NUL is read.</summary>
    /// <param name="memory">The image's bytes in place.</param>
    /// <param name="text">The first byte, or zero.</param>
    /// <returns>The string, empty for zero.</returns>
    internal static string Text(ImageMemory memory, nint text)
    {
        ArgumentNullException.ThrowIfNull(memory);
        if (text == 0)
        {
            return string.Empty;
        }

        var bytes = new List<byte>();
        for (nint at = text; memory(at, 1)[0] != 0; at++)
        {
            bytes.Add(memory(at, 1)[0]);
        }

        return Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(bytes));
    }

    // The JUMP_SLOT tables a dynamic section names: DT_JMPREL, DT_PLTRELSZ, DT_SYMTAB and DT_STRTAB, read up to DT_NULL.
    private static Tables ReadTables(ImageMemory memory, nint bias, nint dynamic)
    {
        nint relocations = 0;
        long relocationBytes = 0;
        nint symbols = 0;
        nint strings = 0;
        for (nint entry = dynamic; Tag(memory, entry) != 0; entry += DynamicEntrySize)
        {
            long tag = Tag(memory, entry);
            nint value = (nint)BinaryPrimitives.ReadInt64LittleEndian(memory(entry + sizeof(long), sizeof(long)));

            // glibc relocates d_ptr values in place on x86_64 and aarch64; an unrelocated value is image-relative.
            nint pointer = value < bias ? bias + value : value;
            switch (tag)
            {
                case JumpRelocations:
                    relocations = pointer;
                    break;
                case JumpRelocationsSize:
                    relocationBytes = value;
                    break;
                case SymbolTable:
                    symbols = pointer;
                    break;
                case StringTable:
                    strings = pointer;
                    break;
            }
        }

        return new Tables(relocations, relocationBytes, symbols, strings);
    }

    private static long Tag(ImageMemory memory, nint entry) => BinaryPrimitives.ReadInt64LittleEndian(memory(entry, sizeof(long)));

    /// <summary>An image's dynamic section and GNU_RELRO range.</summary>
    /// <param name="Dynamic">The dynamic section's address, or zero.</param>
    /// <param name="RelroStart">The start of GNU_RELRO, or zero.</param>
    /// <param name="RelroEnd">The end of GNU_RELRO, or zero.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Segments(nint Dynamic, nint RelroStart, nint RelroEnd);

    /// <summary>The JUMP_SLOT tables a dynamic section names.</summary>
    /// <param name="Relocations">DT_JMPREL, or zero.</param>
    /// <param name="RelocationBytes">DT_PLTRELSZ.</param>
    /// <param name="Symbols">DT_SYMTAB, or zero.</param>
    /// <param name="Strings">DT_STRTAB, or zero.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Tables(nint Relocations, long RelocationBytes, nint Symbols, nint Strings);
}
