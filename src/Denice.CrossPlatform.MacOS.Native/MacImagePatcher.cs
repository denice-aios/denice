// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IImagePatcher"/> adapter: the single owner of libSystem's dyld image walk, <c>vm_protect</c> and
/// <c>mach_task_self_</c> in the native owner table. It reads the image's Mach-O load commands, finds each named symbol's
/// slot through the indirect symbol table, and rewrites the slot with its page made writable for the write. It is
/// <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed unsafe partial class MacImagePatcher : IImagePatcher
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    // libSystem is never unloaded while the process runs: it is loaded once and its handle kept for the process here, in
    // its owner.
    private static nint libSystemLibrary;
    private const uint SegmentCommand64 = 0x19;
    private const uint SymbolTableCommand = 0x2;
    private const uint DynamicSymbolTableCommand = 0xB;
    private const uint IndirectSymbolLocalOrAbsolute = 0xC0000000;
    private const nint PageSize = 0x4000;
    private const int ReadOnly = 0x1;
    private const int ReadWriteCopy = 0x1 | 0x2 | 0x10;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacImagePatcher"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacImagePatcher()
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<ReboundSlot>? RebindImage(string imageSuffix, IReadOnlyDictionary<string, nint> replacements)
    {
        ArgumentException.ThrowIfNullOrEmpty(imageSuffix);
        ArgumentNullException.ThrowIfNull(replacements);
        uint images = DyldImageCount();
        for (uint index = 0; index < images; index++)
        {
            string? name = Marshal.PtrToStringUTF8(DyldGetImageName(index));
            if (name is not null && name.EndsWith(imageSuffix, StringComparison.Ordinal))
            {
                return Rebind(DyldGetImageHeader(index), DyldGetImageSlide(index), replacements);
            }
        }

        return null;
    }

    private static List<ReboundSlot> Rebind(nint header, nint slide, IReadOnlyDictionary<string, nint> replacements)
    {
        uint commands = *(uint*)(header + 16);
        nint command = header + 32;
        nint linkEditBase = 0;
        (uint SymbolOffset, uint StringOffset) symbols = default;
        uint indirectOffset = 0;
        var gots = new List<(nint Address, long Size, uint FirstIndirect)>();
        for (uint index = 0; index < commands; index++)
        {
            uint kind = *(uint*)command;
            uint size = *(uint*)(command + 4);
            if (kind == SegmentCommand64)
            {
                string segment = Marshal.PtrToStringUTF8(command + 8, 16).TrimEnd('\0');
                long address = *(long*)(command + 24);
                long fileOffset = *(long*)(command + 40);
                uint sections = *(uint*)(command + 64);
                if (string.Equals(segment, "__LINKEDIT", StringComparison.Ordinal))
                {
                    linkEditBase = slide + (nint)(address - fileOffset);
                }

                for (uint section = 0; section < sections; section++)
                {
                    nint entry = command + 72 + (nint)(80 * section);
                    string name = Marshal.PtrToStringUTF8(entry, 16).TrimEnd('\0');
                    string owner = Marshal.PtrToStringUTF8(entry + 16, 16).TrimEnd('\0');
                    if (string.Equals(name, "__got", StringComparison.Ordinal) && string.Equals(owner, "__DATA_CONST", StringComparison.Ordinal))
                    {
                        gots.Add((slide + (nint)(*(long*)(entry + 32)), *(long*)(entry + 40), *(uint*)(entry + 68)));
                    }
                }
            }
            else if (kind == SymbolTableCommand)
            {
                symbols = (*(uint*)(command + 8), *(uint*)(command + 16));
            }
            else if (kind == DynamicSymbolTableCommand)
            {
                indirectOffset = *(uint*)(command + 56);
            }

            command += (nint)size;
        }

        if (linkEditBase == 0 || gots.Count == 0 || indirectOffset == 0)
        {
            throw new InvalidOperationException("The image has no __DATA_CONST __got section or indirect symbol table.");
        }

        return PatchGots(gots, linkEditBase, symbols, indirectOffset, replacements);
    }

    private static List<ReboundSlot> PatchGots(List<(nint Address, long Size, uint FirstIndirect)> gots, nint linkEditBase, (uint SymbolOffset, uint StringOffset) symbols, uint indirectOffset, IReadOnlyDictionary<string, nint> replacements)
    {
        if (libSystemLibrary == 0)
        {
            libSystemLibrary = NativeLibrary.Load(LibSystem);
        }

        uint task = *(uint*)NativeLibrary.GetExport(libSystemLibrary, "mach_task_self_");
        var rebound = new List<ReboundSlot>();
        foreach (var got in gots)
        {
            for (long slot = 0; slot < got.Size / 8; slot++)
            {
                uint symbol = *(uint*)(linkEditBase + (nint)indirectOffset + (nint)((got.FirstIndirect + slot) * 4));
                if ((symbol & IndirectSymbolLocalOrAbsolute) != 0)
                {
                    continue;
                }

                uint nameOffset = *(uint*)(linkEditBase + (nint)symbols.SymbolOffset + (nint)(symbol * 16));
                string? name = Marshal.PtrToStringUTF8(linkEditBase + (nint)symbols.StringOffset + (nint)nameOffset);
                if (name is not null && replacements.TryGetValue(name, out nint replacement))
                {
                    rebound.Add(WriteSlot(task, got.Address + (nint)(slot * 8), replacement, name));
                }
            }
        }

        return rebound;
    }

    private static ReboundSlot WriteSlot(uint task, nint slot, nint replacement, string name)
    {
        nint page = slot & ~(PageSize - 1);
        int status = VmProtect(task, page, PageSize, 0, ReadWriteCopy);
        if (status != 0)
        {
            throw new InvalidOperationException($"vm_protect failed with {status} for {name}.");
        }

        nint original = *(nint*)slot;
        *(nint*)slot = replacement;
        _ = VmProtect(task, page, PageSize, 0, ReadOnly);
        return new ReboundSlot(name, slot, original);
    }

    [LibraryImport(LibSystem, EntryPoint = "_dyld_image_count")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial uint DyldImageCount();

    [LibraryImport(LibSystem, EntryPoint = "_dyld_get_image_name")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint DyldGetImageName(uint index);

    [LibraryImport(LibSystem, EntryPoint = "_dyld_get_image_header")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint DyldGetImageHeader(uint index);

    [LibraryImport(LibSystem, EntryPoint = "_dyld_get_image_vmaddr_slide")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint DyldGetImageSlide(uint index);

    [LibraryImport(LibSystem, EntryPoint = "vm_protect")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int VmProtect(uint task, nint address, nint size, int setMaximum, int protection);
}
