// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// Core Foundation reference counting: the one owner of the <c>CoreFoundation</c> framework in the native owner table.
/// Core Video buffers and other Core Foundation objects are owned through it.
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
}
