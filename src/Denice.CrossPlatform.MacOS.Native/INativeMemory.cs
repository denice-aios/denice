// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Native-to-native memory copies: the one owner of libSystem's <c>memmove</c> in the native owner table. A caller that
/// holds two native addresses (a locked Core Video buffer and a browser paint buffer) copies between them through this
/// owner, with no managed bounce buffer and no unsafe code of its own.
/// </summary>
internal interface INativeMemory
{
    /// <summary>Copies <paramref name="rows"/> rows of <paramref name="rowBytes"/> bytes between two native images.</summary>
    /// <param name="destination">The first destination row.</param>
    /// <param name="destinationStride">The bytes between destination rows.</param>
    /// <param name="source">The first source row.</param>
    /// <param name="sourceStride">The bytes between source rows.</param>
    /// <param name="rowBytes">The bytes copied per row; at most each stride.</param>
    /// <param name="rows">The number of rows.</param>
    void CopyRows(nint destination, int destinationStride, nint source, int sourceStride, int rowBytes, int rows);
}
