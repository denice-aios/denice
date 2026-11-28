// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Reads one loaded 64-bit ELF image's structures from memory, with no native call: its program headers (the dynamic
/// segment and the GNU_RELRO range) and the JUMP_SLOT relocations named through its dynamic section's DT_JMPREL,
/// DT_PLTRELSZ, DT_SYMTAB and DT_STRTAB. The image is described by its load bias and program headers, exactly as
/// dl_iterate_phdr reports it.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Reads a loaded image's ELF structures in place; the loader owns them for the image's lifetime.")]
internal static unsafe class ElfImage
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

    /// <summary>Finds the dynamic segment and the GNU_RELRO range among an image's program headers.</summary>
    /// <param name="bias">The image's load bias.</param>
    /// <param name="headers">The first Elf64_Phdr.</param>
    /// <param name="count">The number of program headers.</param>
    /// <returns>The dynamic section's address (zero when absent) and the GNU_RELRO range (zero when absent).</returns>
    internal static Segments ReadSegments(nint bias, nint headers, int count)
    {
        nint dynamic = 0;
        nint relroStart = 0;
        nint relroEnd = 0;
        for (int index = 0; index < count; index++)
        {
            nint header = headers + (ProgramHeaderSize * index);
            uint type = *(uint*)header;
            nint address = bias + (nint)(*(ulong*)(header + 16));
            if (type == DynamicSegment)
            {
                dynamic = address;
            }
            else if (type == RelroSegment)
            {
                relroStart = address;
                relroEnd = address + (nint)(*(ulong*)(header + 40));
            }
        }

        return new Segments(dynamic, relroStart, relroEnd);
    }

    /// <summary>Reads every JUMP_SLOT relocation's symbol name and slot address.</summary>
    /// <param name="bias">The image's load bias.</param>
    /// <param name="dynamic">The image's dynamic section, or zero.</param>
    /// <returns>Each imported name's slot address.</returns>
    internal static Dictionary<string, nint> ReadJumpSlots(nint bias, nint dynamic)
    {
        var slots = new Dictionary<string, nint>(StringComparer.Ordinal);
        if (dynamic == 0)
        {
            return slots;
        }

        nint relocations = 0;
        long relocationBytes = 0;
        nint symbols = 0;
        nint strings = 0;
        for (nint entry = dynamic; *(long*)entry != 0; entry += DynamicEntrySize)
        {
            long tag = *(long*)entry;
            nint value = *(nint*)(entry + 8);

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

        if (relocations == 0 || symbols == 0 || strings == 0)
        {
            return slots;
        }

        for (long offset = 0; offset + RelocationSize <= relocationBytes; offset += RelocationSize)
        {
            nint relocation = relocations + (nint)offset;
            ulong info = *(ulong*)(relocation + 8);
            uint type = (uint)info;
            if (type is not (X64JumpSlot or Arm64JumpSlot))
            {
                continue;
            }

            uint nameOffset = *(uint*)(symbols + (nint)((info >> 32) * SymbolSize));
            string symbol = Text(strings + (nint)nameOffset);
            if (symbol.Length > 0)
            {
                slots[symbol] = bias + (nint)(*(ulong*)relocation);
            }
        }

        return slots;
    }

    /// <summary>Reads a NUL-terminated UTF-8 string in place.</summary>
    /// <param name="text">The first byte, or zero.</param>
    /// <returns>The string, empty for zero.</returns>
    internal static string Text(nint text) =>
        text == 0 ? string.Empty : Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)text));

    /// <summary>An image's dynamic section and GNU_RELRO range.</summary>
    /// <param name="Dynamic">The dynamic section's address, or zero.</param>
    /// <param name="RelroStart">The start of GNU_RELRO, or zero.</param>
    /// <param name="RelroEnd">The end of GNU_RELRO, or zero.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Segments(nint Dynamic, nint RelroStart, nint RelroEnd);
}
