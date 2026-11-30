// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The loaded-module owner (<c>kernel32</c>'s module and page-protection family, and <c>mmdevapi.dll</c>'s exports): the
/// one owner of <c>GetModuleHandleW</c>, <c>VirtualProtect</c> and <c>GetProcAddress</c> in the native owner table. The
/// desktop window registers its class with the process module; the browser audio redirection reads libcef.dll's mapped
/// image and rewrites its import slots through it; the audio redirection proof resolves MMDevAPI's exports through it.
/// </summary>
internal interface IImagePatcher
{
    /// <summary>Finds a module already loaded in the process (<c>GetModuleHandleW</c>); it takes no reference.</summary>
    /// <param name="name">The module, such as "libcef.dll", or <see langword="null"/> for the process executable.</param>
    /// <returns>The module base, or zero when the module is not loaded.</returns>
    nint FindModule(string? name);

    /// <summary>Views a loaded module's whole mapped image, bounded by its PE header's SizeOfImage.</summary>
    /// <param name="module">The module base, as <see cref="FindModule"/> returns it.</param>
    /// <returns>The image, valid while the module stays loaded.</returns>
    ReadOnlySpan<byte> MappedImage(nint module);

    /// <summary>
    /// Replaces the function address in one import slot of a loaded image, making the slot writable for the write and
    /// restoring its protection after (<c>VirtualProtect</c>).
    /// </summary>
    /// <param name="slot">The slot's address.</param>
    /// <param name="replacement">The new function address.</param>
    /// <param name="original">Receives the address the slot held, or zero when the slot could not be made writable.</param>
    /// <returns><see langword="false"/> when the slot could not be made writable; it is then unchanged.</returns>
    bool TryReplaceSlot(nint slot, nint replacement, out nint original);

    /// <summary>Loads MMDevAPI (<c>mmdevapi.dll</c>), for the audio redirection proof's export checks.</summary>
    /// <returns>The module base; the process keeps the reference.</returns>
    nint LoadAudioEndpointModule();

    /// <summary>Resolves an export by ordinal (<c>GetProcAddress</c>).</summary>
    /// <param name="module">The module base.</param>
    /// <param name="ordinal">The ordinal.</param>
    /// <returns>The function, or zero when the module has no such ordinal.</returns>
    nint ResolveOrdinal(nint module, int ordinal);

    /// <summary>Resolves an export by name.</summary>
    /// <param name="module">The module base.</param>
    /// <param name="name">The export name.</param>
    /// <returns>The function, or zero when the module has no such export.</returns>
    nint ResolveExport(nint module, string name);
}
