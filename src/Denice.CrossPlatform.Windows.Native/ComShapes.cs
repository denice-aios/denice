// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The <see cref="IComShapes"/>: every COM call, wrapper and borrowed pointer is <see cref="IComRuntime"/>'s, fetched from
/// the lookup at each call, so it holds no pointer and no service. Made only in the assembly's Register method and handed
/// out only as its interface.
/// </summary>
internal sealed class ComShapes : IComShapes
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ComShapes"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal ComShapes()
    {
    }

    /// <inheritdoc />
    public nint TaskString(string text) => ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(MemoryMarshal.AsBytes((text + '\0').AsSpan()));

    /// <inheritdoc />
    public nint TaskFormat(int rate, int channels, int bits, bool floating)
    {
        Span<byte> format = stackalloc byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(format, rate, channels, bits, floating);
        return ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(format);
    }

    /// <inheritdoc />
    public WaveFormat ReadFormat(nint format)
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        return WaveFormat.Read(com.Borrow<byte>(format, WaveFormat.SizeOf(com.Borrow<ushort>(format, 1)[0])));
    }

    /// <inheritdoc />
    public T Take<T>(nint pointer)
        where T : class
    {
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        T wrapped = com.Wrap<T>(pointer);
        _ = com.Release(pointer);
        return wrapped;
    }
}
