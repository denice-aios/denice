// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The loaded-module owner (<c>kernel32</c>'s module family): the one owner of <c>GetModuleHandleW</c> in the native owner
/// table. The desktop window registers its class with the process module, and the browser audio redirection finds
/// libcef.dll's image through it.
/// </summary>
internal interface IImagePatcher
{
    /// <summary>Finds a module already loaded in the process (<c>GetModuleHandleW</c>); it takes no reference.</summary>
    /// <param name="name">The module, such as "libcef.dll", or <see langword="null"/> for the process executable.</param>
    /// <returns>The module base, or zero when the module is not loaded.</returns>
    nint FindModule(string? name);
}
