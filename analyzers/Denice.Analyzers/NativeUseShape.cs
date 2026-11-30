// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// The six shapes of native use the native owner table confines (core-layering design §2). Each is legal only inside its
/// library's owner class, in that owner's assembly; <see cref="NativeInteropUse"/> recognizes them.
/// </summary>
internal enum NativeUseShape
{
    /// <summary>Not a native use.</summary>
    None,

    /// <summary>A P/Invoke (<c>[DllImport]</c>/<c>[LibraryImport]</c>) declaration or call.</summary>
    PInvoke,

    /// <summary>A use of a <c>System.Runtime.InteropServices.Marshal</c> member.</summary>
    Marshal,

    /// <summary>Any <c>System.Runtime.InteropServices.NativeLibrary</c> member use.</summary>
    NativeLibrary,

    /// <summary>A call through an unmanaged function pointer.</summary>
    FunctionPointerInvocation,

    /// <summary>The address of an <c>[UnmanagedCallersOnly]</c> method.</summary>
    UnmanagedCallersOnlyAddress,

    /// <summary>The creation of a <c>System.Runtime.InteropServices.ComWrappers</c> instance.</summary>
    ComWrappersCreation,
}
