// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="INativeMemory"/> adapter: the single owner of libSystem's <c>memmove</c> in the native owner table.
/// Its <c>LibraryImport</c> declaration is its own private member. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed partial class NativeMemoryCopier : INativeMemory
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NativeMemoryCopier"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal NativeMemoryCopier()
    {
    }

    /// <inheritdoc />
    public void CopyRows(nint destination, int destinationStride, nint source, int sourceStride, int rowBytes, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rowBytes, destinationStride);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rowBytes, sourceStride);
        for (int row = 0; row < rows; row++)
        {
            _ = MoveMemory(destination + (row * (nint)destinationStride), source + (row * (nint)sourceStride), (nuint)rowBytes);
        }
    }

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "memmove")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint MoveMemory(nint destination, nint source, nuint length);
}
