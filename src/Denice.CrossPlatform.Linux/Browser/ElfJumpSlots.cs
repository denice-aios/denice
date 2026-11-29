// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The JUMP_SLOT relocations of one loaded ELF image (found with dl_iterate_phdr and read by <see cref="ElfImage"/>), and
/// the patching of a slot even inside the image's read-only GNU_RELRO segment. Only the named image's own imports change;
/// every other image keeps its bindings.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: reads loaded ELF structures and rewrites one image's import slots.")]
internal sealed unsafe partial class ElfJumpSlots
{
    private const string LibC = "libc.so.6";
    private const int ReadOnly = 1;
    private const int ReadWrite = 3;
    private static string? wantedSuffix;
    private static ElfJumpSlots? found;
    private readonly Dictionary<string, nint> _slots;

    private ElfJumpSlots(string path, nint baseAddress, Dictionary<string, nint> slots, nint relroStart, nint relroEnd)
    {
        Path = path;
        BaseAddress = baseAddress;
        _slots = slots;
        RelroStart = relroStart;
        RelroEnd = relroEnd;
    }

    /// <summary>Gets the image's path.</summary>
    internal string Path { get; }

    /// <summary>Gets the image's load bias.</summary>
    internal nint BaseAddress { get; }

    /// <summary>Gets the start of the image's GNU_RELRO segment, or zero.</summary>
    internal nint RelroStart { get; }

    /// <summary>Gets the end of the image's GNU_RELRO segment, or zero.</summary>
    internal nint RelroEnd { get; }

    /// <summary>Gets the number of JUMP_SLOT relocations.</summary>
    internal int Count => _slots.Count;

    /// <summary>Gets the imported names that have a JUMP_SLOT.</summary>
    internal IEnumerable<string> Names => _slots.Keys;

    /// <summary>Finds a loaded image by path suffix and reads its JUMP_SLOTs.</summary>
    /// <param name="suffix">The path suffix, such as "/libcef.so".</param>
    /// <returns>The image's slots.</returns>
    internal static ElfJumpSlots Find(string suffix)
    {
        wantedSuffix = suffix;
        found = null;
        _ = DlIteratePhdr(&Visit, 0);
        return Volatile.Read(ref found) ?? throw new InvalidOperationException($"No loaded image ends with {suffix}.");
    }

    /// <summary>Gets one import's slot address.</summary>
    /// <param name="name">The imported symbol.</param>
    /// <returns>The slot, or zero when the image has no JUMP_SLOT for it.</returns>
    internal nint Slot(string name) => _slots.GetValueOrDefault(name);

    /// <summary>Replaces one import's bound target and returns the original target.</summary>
    /// <param name="name">The imported symbol.</param>
    /// <param name="replacement">The new target.</param>
    /// <returns>The target the slot held, which the replacement forwards to.</returns>
    internal nint Patch(string name, nint replacement)
    {
        nint slot = Slot(name);
        if (slot == 0)
        {
            throw new InvalidOperationException($"{Path} has no JUMP_SLOT for {name}.");
        }

        nint page = GetPageSize();
        nint start = slot & ~(page - 1);
        if (MemoryProtect(start, (nuint)page, ReadWrite) != 0)
        {
            throw new InvalidOperationException($"mprotect could not make the {name} slot writable.");
        }

        nint original = *(nint*)slot;
        *(nint*)slot = replacement;
        bool relro = slot >= RelroStart && slot < RelroEnd;
        if (relro)
        {
            _ = MemoryProtect(start, (nuint)page, ReadOnly);
        }

        AudioTrace.Note($"patched {name} slot 0x{slot:x} (image offset 0x{slot - BaseAddress:x}, in GNU_RELRO={relro}, bound before patch={original != 0}) from 0x{original:x}");
        return original;
    }

    [UnmanagedCallersOnly]
    private static int Visit(nint info, nuint size, nint data)
    {
        // struct dl_phdr_info: dlpi_addr (0), dlpi_name (8), dlpi_phdr (16), dlpi_phnum (24).
        string name = ElfImage.Text(*(nint*)(info + 8));
        if (found is not null || wantedSuffix is null || !name.EndsWith(wantedSuffix, StringComparison.Ordinal))
        {
            return 0;
        }

        nint bias = *(nint*)info;
        ElfImage.Segments segments = ElfImage.ReadSegments(bias, *(nint*)(info + 16), *(ushort*)(info + 24));
        found = new ElfJumpSlots(name, bias, ElfImage.ReadJumpSlots(bias, segments.Dynamic), segments.RelroStart, segments.RelroEnd);
        return 1;
    }

    [LibraryImport(LibC, EntryPoint = "dl_iterate_phdr")]
    private static partial int DlIteratePhdr(delegate* unmanaged<nint, nuint, nint, int> callback, nint data);

    [LibraryImport(LibC, EntryPoint = "mprotect")]
    private static partial int MemoryProtect(nint address, nuint length, int protection);

    [LibraryImport(LibC, EntryPoint = "getpagesize")]
    private static partial int GetPageSizeNative();

    /// <summary>The page size every JUMP_SLOT patch (<see cref="Patch"/>: dlsym and every snd_pcm_* slot) aligns its mprotect call with.</summary>
    /// <returns>The page size.</returns>
    private static nint GetPageSize() => GetPageSizeNative();
}
