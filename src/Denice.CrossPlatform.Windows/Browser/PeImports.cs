// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The import slots of one loaded module (libcef.dll), from its <see cref="PeImportTable"/>, and the patching of one
/// slot. A delay-load slot still holding an address inside the image is the unresolved delay-load thunk; replacing it
/// means the delay-load helper never runs for that import.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: reads the loaded PE image and rewrites its import slots.")]
internal sealed unsafe partial class PeImports
{
    private const uint ReadWrite = 0x04;
    private readonly PeImportTable _table;

    private PeImports(nint module, PeImportTable table)
    {
        Module = module;
        _table = table;
    }

    /// <summary>Gets the module base.</summary>
    internal nint Module { get; }

    /// <summary>Gets the image size.</summary>
    internal uint Size => _table.ImageSize;

    /// <summary>Gets every import key ("dll!name" or "dll!#ordinal", any case, "delay:" prefix for delay imports).</summary>
    internal IEnumerable<string> Keys => _table.Keys;

    /// <summary>Reads a loaded module's import slots.</summary>
    /// <param name="moduleName">The module, such as "libcef.dll".</param>
    /// <returns>The slots.</returns>
    internal static PeImports Find(string moduleName)
    {
        nint module = GetModuleHandle(moduleName);
        if (module == 0)
        {
            throw new InvalidOperationException(moduleName + " is not loaded.");
        }

        // SizeOfImage bounds the mapped image; the headers that hold it are read first.
        byte* image = (byte*)module;
        uint size = *(uint*)(image + *(int*)(image + 0x3C) + 24 + 56);
        return new PeImports(module, PeImportTable.Read(new ReadOnlySpan<byte>(image, (int)size)));
    }

    /// <summary>Gets a slot.</summary>
    /// <param name="key">The import key.</param>
    /// <returns>The slot address, or zero.</returns>
    internal nint Slot(string key)
    {
        long offset = _table.Slot(key);
        return offset < 0 ? 0 : Module + (nint)offset;
    }

    /// <summary>Replaces a slot's target and returns what it held.</summary>
    /// <param name="key">The import key.</param>
    /// <param name="replacement">The new target.</param>
    /// <returns>The previous target.</returns>
    internal nint Patch(string key, nint replacement)
    {
        nint slot = Slot(key);
        if (slot == 0)
        {
            throw new InvalidOperationException("libcef.dll has no import slot " + key + ".");
        }

        uint previous;
        if (VirtualProtect(slot, (nuint)sizeof(nint), ReadWrite, &previous) == 0)
        {
            throw new InvalidOperationException("VirtualProtect failed for " + key + ".");
        }

        nint original = *(nint*)slot;
        *(nint*)slot = replacement;
        _ = VirtualProtect(slot, (nuint)sizeof(nint), previous, &previous);
        AudioTrace.Note($"patched {key} slot 0x{slot:x} (was 0x{original:x}, unresolved delay-load thunk={_table.IsInside(Module, original)})");
        return original;
    }

    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string name);

    [LibraryImport("kernel32", EntryPoint = "VirtualProtect")]
    private static partial int VirtualProtect(nint address, nuint size, uint protection, uint* previous);
}
