// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Native memory a test lends to a COM, WASAPI, SAPI or wave-out call, as a native caller would: COM task memory from the
/// COM runtime owner (<see cref="IComRuntime"/>), so the tests hold no pointer and no unsafe code.
/// </summary>
internal sealed class TaskMemory : IDisposable
{
    private readonly int _length;

    private TaskMemory(nint address, int length)
    {
        Address = address;
        _length = length;
    }

    /// <summary>Gets the memory's address.</summary>
    internal nint Address { get; }

    /// <summary>Gets the memory's bytes.</summary>
    internal Span<byte> Bytes => ServiceLookup.Get<IComRuntime>().Borrow<byte>(Address, _length);

    /// <inheritdoc />
    public void Dispose() => ServiceLookup.Get<IComRuntime>().FreeTaskMemory(Address);

    /// <summary>Copies bytes into new memory.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The memory.</returns>
    internal static TaskMemory Of(ReadOnlySpan<byte> bytes) => new(ServiceLookup.Get<IComRuntime>().CopyToTaskMemory(bytes), bytes.Length);

    /// <summary>Allocates zeroed memory, such as an out parameter's.</summary>
    /// <param name="length">The size in bytes.</param>
    /// <returns>The memory.</returns>
    internal static TaskMemory Zeroed(int length) => Of(new byte[length]);

    /// <summary>Writes a WAVEFORMATEXTENSIBLE.</summary>
    /// <param name="rate">The rate.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="bits">The bits per sample.</param>
    /// <param name="floating">Whether the samples are IEEE float.</param>
    /// <returns>The memory.</returns>
    internal static TaskMemory Format(int rate, int channels, int bits, bool floating)
    {
        byte[] format = new byte[WaveFormat.ExtensibleSize];
        WaveFormat.WriteExtensible(format, rate, channels, bits, floating);
        return Of(format);
    }

    /// <summary>Writes a zero-terminated UTF-16 string, as COM passes endpoint ids.</summary>
    /// <param name="text">The string.</param>
    /// <returns>The memory.</returns>
    internal static TaskMemory Text(string text) => Of(MemoryMarshal.AsBytes((text + '\0').AsSpan()));

    /// <summary>Reads the value at the start of the memory.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <returns>The value.</returns>
    internal T Read<T>()
        where T : unmanaged => MemoryMarshal.Read<T>(Bytes);
}
