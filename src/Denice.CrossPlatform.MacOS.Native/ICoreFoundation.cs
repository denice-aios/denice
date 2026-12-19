// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Core Foundation reference counting: the one owner of the <c>CoreFoundation</c> framework in the native owner table.
/// Core Video buffers and other Core Foundation objects are owned through it, and <see cref="CodeSigning"/> reads the
/// Security framework's dictionaries, arrays and data through it.
/// </summary>
internal interface ICoreFoundation
{
    /// <summary>Takes ownership of a retained Core Foundation object, released with <c>CFRelease</c>.</summary>
    /// <param name="value">The retained reference.</param>
    /// <returns>The owning handle.</returns>
    RetainedObject Own(nint value);

    /// <summary>Takes another owned reference to a Core Foundation object (<c>CFRetain</c>).</summary>
    /// <param name="value">The owned object.</param>
    /// <returns>The new reference, released independently.</returns>
    RetainedObject Retain(RetainedObject value);

    /// <summary>Creates a file URL from a file-system path (<c>CFURLCreateFromFileSystemRepresentation</c>).</summary>
    /// <param name="path">The path.</param>
    /// <returns>The URL; invalid when the path cannot be turned into one.</returns>
    RetainedObject CreateFileUrl(string path);

    /// <summary>Reads a dictionary value without retaining it (<c>CFDictionaryGetValue</c>).</summary>
    /// <param name="dictionary">The dictionary.</param>
    /// <param name="key">The key.</param>
    /// <returns>The borrowed value, or zero when absent.</returns>
    nint DictionaryValue(RetainedObject dictionary, nint key);

    /// <summary>Counts an array's elements (<c>CFArrayGetCount</c>).</summary>
    /// <param name="array">The borrowed array.</param>
    /// <returns>The element count.</returns>
    long ArrayCount(nint array);

    /// <summary>Reads an array element without retaining it (<c>CFArrayGetValueAtIndex</c>).</summary>
    /// <param name="array">The borrowed array.</param>
    /// <param name="index">The element index.</param>
    /// <returns>The borrowed element.</returns>
    nint ArrayValue(nint array, long index);

    /// <summary>Copies a data object's bytes (<c>CFDataGetLength</c>, <c>CFDataGetBytePtr</c>).</summary>
    /// <param name="data">The data object.</param>
    /// <returns>The bytes.</returns>
    byte[] CopyBytes(RetainedObject data);
}
