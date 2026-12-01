// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The loaded-image patcher: the one owner of libSystem's dyld image walk, <c>vm_protect</c> and <c>mach_task_self_</c>
/// in the native owner table (core-layering design §2). It rewrites another loaded image's import slots; the replacement
/// addresses come from the owner of the replaced functions.
/// </summary>
internal interface IImagePatcher
{
    /// <summary>
    /// Replaces the <c>__DATA_CONST __got</c> entries of the first loaded image whose path ends with
    /// <paramref name="imageSuffix"/>, for each symbol named in <paramref name="replacements"/>. The replacements stay
    /// installed until the process exits.
    /// </summary>
    /// <param name="imageSuffix">The end of the image's path.</param>
    /// <param name="replacements">Each symbol's replacement address.</param>
    /// <returns>The slots replaced, or <see langword="null"/> when no such image is loaded.</returns>
    IReadOnlyList<ReboundSlot>? RebindImage(string imageSuffix, IReadOnlyDictionary<string, nint> replacements);
}
