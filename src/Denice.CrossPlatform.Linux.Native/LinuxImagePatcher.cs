// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owned <see cref="IImagePatcher"/> adapter: the single owner of libc's image family (<c>dl_iterate_phdr</c>,
/// <c>mprotect</c>, <c>getpagesize</c>, <c>dlsym</c>) in the native owner table. Its <c>LibraryImport</c> declarations, the
/// <c>dl_iterate_phdr</c> visitor and the <c>dlsym</c> replacement are its own private members; the replacement only
/// translates its arguments and forwards to the real dlsym, then lets the <see cref="ISymbolLookupTarget"/> decide. It is
/// made only in this assembly's <see cref="Registration.Register"/> and handed out by the lookup as its interface.
/// </summary>
internal sealed unsafe partial class LinuxImagePatcher : IImagePatcher
{
    private const string LibC = "libc.so.6";
    private const int ReadOnly = 1;
    private const int ReadWrite = 3;
    private const nint RtldNext = -1;

    // The native callback slots (Tim's "strict"): written by Redirect before the dlsym slot is patched, and read only
    // inside the [UnmanagedCallersOnly] Dlsym replacement, on whatever thread the patched image calls dlsym.
    private static ISymbolLookupTarget? lookupTarget;
    private static nint realDlsym;
    private static nint libc;

    /// <summary>Initializes a new instance of the <see cref="LinuxImagePatcher"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal LinuxImagePatcher()
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<LoadedImage> LoadedImages()
    {
        var images = new List<LoadedImage>();
        GCHandle box = GCHandle.Alloc(images);
        try
        {
            _ = DlIteratePhdr(&Visit, GCHandle.ToIntPtr(box));
        }
        finally
        {
            box.Free();
        }

        return images;
    }

    /// <inheritdoc />
    public ReadOnlySpan<byte> View(nint address, int length)
    {
        ArgumentOutOfRangeException.ThrowIfZero(address);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        return new ReadOnlySpan<byte>((void*)address, length);
    }

    /// <inheritdoc />
    public nint ReplaceSlot(nint slot, nint replacement, bool relro)
    {
        ArgumentOutOfRangeException.ThrowIfZero(slot);
        nint page = GetPageSize();
        nint start = slot & ~(page - 1);
        if (MemoryProtect(start, (nuint)page, ReadWrite) != 0)
        {
            throw new InvalidOperationException($"mprotect could not make the slot at 0x{slot:x} writable.");
        }

        nint original = *(nint*)slot;
        *(nint*)slot = replacement;
        if (relro)
        {
            _ = MemoryProtect(start, (nuint)page, ReadOnly);
        }

        return original;
    }

    /// <inheritdoc />
    public void RedirectSymbolLookups(ISymbolLookupTarget target, Func<nint, nint> patch)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(patch);
        Redirect(target, patch);
    }

    // The replacement is static (an [UnmanagedCallersOnly] function), so what it forwards to is process-wide.
    private static void Redirect(ISymbolLookupTarget target, Func<nint, nint> patch)
    {
        if (Interlocked.CompareExchange(ref lookupTarget, target, null) is not null)
        {
            throw new InvalidOperationException("Symbol lookups are already redirected in this process.");
        }

        libc = NativeLibrary.Load(LibC);
        realDlsym = patch((nint)(delegate* unmanaged<nint, byte*, nint>)&Dlsym);
    }

    [UnmanagedCallersOnly]
    private static int Visit(nint info, nuint size, nint data)
    {
        // struct dl_phdr_info: dlpi_addr (0), dlpi_name (8), dlpi_phdr (16), dlpi_phnum (24).
        if (GCHandle.FromIntPtr(data).Target is List<LoadedImage> images)
        {
            images.Add(new LoadedImage(Text(*(byte**)(info + 8)), *(nint*)info, *(nint*)(info + 16), *(ushort*)(info + 24)));
        }

        return 0;
    }

    [UnmanagedCallersOnly]
    private static nint Dlsym(nint handle, byte* symbol)
    {
        var lookup = (delegate* unmanaged<nint, byte*, nint>)realDlsym;
        nint real;
        if (handle == RtldNext)
        {
            // The real dlsym resolves RTLD_NEXT relative to its caller, which is now this replacement rather than the patched
            // image, so it would find nothing. The image's RTLD_NEXT lookups name libc functions ("close"); they are looked up
            // in libc, then in the global scope.
            real = lookup(libc, symbol);
            real = real != 0 ? real : lookup(0, symbol);
        }
        else
        {
            real = lookup(handle, symbol);
        }

        if (lookupTarget is not { } target)
        {
            return real;
        }

        string? name = symbol == null ? null : Text(symbol);
        return target.Resolve(name, real);
    }

    private static string Text(byte* text) =>
        text == null ? string.Empty : Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text));

    private static nint GetPageSize() => GetPageSizeNative();

    [LibraryImport(LibC, EntryPoint = "dl_iterate_phdr")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int DlIteratePhdr(delegate* unmanaged<nint, nuint, nint, int> callback, nint data);

    [LibraryImport(LibC, EntryPoint = "mprotect")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int MemoryProtect(nint address, nuint length, int protection);

    [LibraryImport(LibC, EntryPoint = "getpagesize")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int GetPageSizeNative();
}
