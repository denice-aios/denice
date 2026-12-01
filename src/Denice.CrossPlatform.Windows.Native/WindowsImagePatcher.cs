// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The owned <see cref="IImagePatcher"/> adapter: the single owner of kernel32's <c>GetModuleHandleW</c>,
/// <c>VirtualProtect</c> and <c>GetProcAddress</c>, and of <c>mmdevapi.dll</c>, in the native owner table. Its
/// <c>LibraryImport</c> declarations are its own private members and its pointer reads and slot writes stay inside it.
/// It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed unsafe partial class WindowsImagePatcher : IImagePatcher
{
    private const string Kernel32 = "kernel32";
    private const string AudioEndpoints = "mmdevapi.dll";
    private const uint ReadWrite = 0x04;

    // Private constructor (Wall 1): only this class constructs it.
    private WindowsImagePatcher()
    {
    }

    /// <summary>Gets the loaded-module owner, as its interface.</summary>
    internal static IImagePatcher Shared { get; } = new WindowsImagePatcher();

    /// <inheritdoc />
    public nint FindModule(string? name)
    {
        // An empty name is no module; null is the process executable.
        if (name is { Length: 0 })
        {
            throw new ArgumentException("A module name is not empty.", nameof(name));
        }

        return GetModuleHandle(name);
    }

    /// <inheritdoc />
    public ReadOnlySpan<byte> MappedImage(nint module)
    {
        ArgumentOutOfRangeException.ThrowIfZero(module);

        // SizeOfImage (PE optional header + 56) bounds the mapped image; the headers that hold it are read first.
        byte* image = (byte*)module;
        uint size = *(uint*)(image + *(int*)(image + 0x3C) + 24 + 56);
        return new ReadOnlySpan<byte>(image, (int)size);
    }

    /// <inheritdoc />
    public bool TryReplaceSlot(nint slot, nint replacement, out nint original)
    {
        ArgumentOutOfRangeException.ThrowIfZero(slot);
        uint previous;
        if (VirtualProtect(slot, (nuint)sizeof(nint), ReadWrite, &previous) == 0)
        {
            original = 0;
            return false;
        }

        original = *(nint*)slot;
        *(nint*)slot = replacement;
        _ = VirtualProtect(slot, (nuint)sizeof(nint), previous, &previous);
        return true;
    }

    /// <inheritdoc />
    public nint LoadAudioEndpointModule() => NativeLibrary.Load(AudioEndpoints);

    /// <inheritdoc />
    public nint ResolveOrdinal(nint module, int ordinal)
    {
        ArgumentOutOfRangeException.ThrowIfZero(module);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ordinal);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ordinal, ushort.MaxValue);
        return GetProcAddress(module, ordinal);
    }

    /// <inheritdoc />
    public nint ResolveExport(nint module, string name)
    {
        ArgumentOutOfRangeException.ThrowIfZero(module);
        ArgumentException.ThrowIfNullOrEmpty(name);
        return NativeLibrary.TryGetExport(module, name, out nint function) ? function : 0;
    }

    [LibraryImport(Kernel32, EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetModuleHandle(string? name);

    [LibraryImport(Kernel32, EntryPoint = "VirtualProtect")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int VirtualProtect(nint address, nuint size, uint protection, uint* previous);

    // An ordinal is passed in the low word of the name argument (MAKEINTRESOURCE).
    [LibraryImport(Kernel32, EntryPoint = "GetProcAddress")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint GetProcAddress(nint module, nint ordinal);
}
