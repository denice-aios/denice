// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The loaded-image owner (libc's image family: <c>dl_iterate_phdr</c>, <c>mprotect</c>, <c>getpagesize</c> and
/// <c>dlsym</c>): the one owner of those calls in the native owner table. It lists the loaded ELF images, hands out a
/// read-only view of a loaded image's bytes, rewrites one import slot, and answers a patched <c>dlsym</c> slot with a
/// lookup a <see cref="ISymbolLookupTarget"/> decides. Every pointer stays inside the owner.
/// </summary>
internal interface IImagePatcher
{
    /// <summary>Lists every image loaded in the process (<c>dl_iterate_phdr</c>).</summary>
    /// <returns>Each image as the loader reports it.</returns>
    IReadOnlyList<LoadedImage> LoadedImages();

    /// <summary>
    /// Views bytes of a loaded image in place. The caller names only addresses the image's own structures (program
    /// headers, dynamic section, relocation, symbol and string tables) say are mapped; the view is valid while the image
    /// stays loaded.
    /// </summary>
    /// <param name="address">The first byte.</param>
    /// <param name="length">The bytes viewed.</param>
    /// <returns>The view.</returns>
    ReadOnlySpan<byte> View(nint address, int length);

    /// <summary>
    /// Replaces the function an import slot holds (<c>mprotect</c> on the slot's page, then the write), making the page
    /// read-only again when the slot is inside GNU_RELRO.
    /// </summary>
    /// <param name="slot">The slot's address.</param>
    /// <param name="replacement">The new function.</param>
    /// <param name="relro">Whether the slot is inside the image's GNU_RELRO segment.</param>
    /// <returns>The function the slot held.</returns>
    /// <exception cref="InvalidOperationException">The slot's page could not be made writable.</exception>
    nint ReplaceSlot(nint slot, nint replacement, bool relro);

    /// <summary>
    /// Takes over an image's <c>dlsym</c>: <paramref name="patch"/> receives the owner's replacement, puts it in the
    /// image's dlsym slot and returns the function the slot held, which the replacement forwards every lookup to before
    /// <paramref name="target"/> decides what the image receives. Once per process.
    /// </summary>
    /// <param name="target">What decides each lookup's answer.</param>
    /// <param name="patch">Puts the replacement in the slot and returns the original.</param>
    /// <exception cref="InvalidOperationException">The lookups are already redirected.</exception>
    void RedirectSymbolLookups(ISymbolLookupTarget target, Func<nint, nint> patch);
}
