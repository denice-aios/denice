// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// An AudioConverter and the source its input procedure pulls. Disposing it disposes the converter through
/// <see cref="AudioToolbox"/> and then releases the source. Only <see cref="AudioToolbox"/> constructs it, and it crosses
/// only inside a <see cref="ConverterReference"/>.
/// </summary>
internal sealed class AudioConverterHandle : SafeHandle
{
    private GCHandle _source;

    private AudioConverterHandle(nint converter, GCHandle source)
        : base(0, ownsHandle: true)
    {
        _source = source;
        SetHandle(converter);
    }

    /// <inheritdoc />
    public override bool IsInvalid => handle == 0;

    /// <summary>Gets the source's handle, the input procedure's context.</summary>
    internal nint Context => GCHandle.ToIntPtr(_source);

    /// <summary>Takes ownership of a created converter and its source's handle.</summary>
    /// <param name="converter">The converter.</param>
    /// <param name="source">The source's handle.</param>
    /// <returns>The owning handle.</returns>
    internal static AudioConverterHandle Own(nint converter, GCHandle source) => new(converter, source);

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        AudioToolbox.ReleaseConverter(handle);
        _source.Free();
        return true;
    }
}
