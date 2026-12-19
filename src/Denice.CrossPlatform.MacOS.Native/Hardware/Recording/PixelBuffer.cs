// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

/// <summary>
/// The owned <see cref="IPixelBuffer"/> adapter: the native steps on a retained <c>CVPixelBuffer</c> reference
/// (<see cref="PixelBufferState"/>). It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and
/// handed out only as its interface. It is the native owner of the Core Video pixel-buffer access family (its
/// <c>LibraryImport</c> declarations are its own private members); its reference counting goes through
/// <see cref="ICoreFoundation"/> and its row copies through <see cref="INativeMemory"/>.
/// </summary>
internal sealed partial class PixelBuffer : IPixelBuffer
{
    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

    /// <summary>
    /// Initializes a new instance of the <see cref="PixelBuffer"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal PixelBuffer()
    {
    }

    /// <inheritdoc />
    public nint Surface(PixelBufferState buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return CVPixelBufferGetIOSurface(buffer.Handle);
    }

    /// <inheritdoc />
    public void CopyFrom(PixelBufferState buffer, nint bgra, int stride)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        int result = CVPixelBufferLockBaseAddress(buffer.Handle, 0);
        if (result != 0)
        {
            throw new IOException($"Cannot lock recording pixel buffer: {result}.");
        }

        try
        {
            nint target = CVPixelBufferGetBaseAddress(buffer.Handle);
            int targetStride = checked((int)CVPixelBufferGetBytesPerRow(buffer.Handle));
            ServiceLookup.Get<INativeMemory>().CopyRows(target, targetStride, bgra, stride, buffer.Width * 4, buffer.Height);
        }
        finally
        {
            _ = CVPixelBufferUnlockBaseAddress(buffer.Handle, 0);
        }
    }

    /// <inheritdoc />
    public PixelBufferState Retain(PixelBufferState buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return new PixelBufferState(ServiceLookup.Get<ICoreFoundation>().Retain(buffer.Handle), buffer.Width, buffer.Height);
    }

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CVPixelBufferGetIOSurface(RetainedObject buffer);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CVPixelBufferLockBaseAddress(RetainedObject buffer, nuint flags);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int CVPixelBufferUnlockBaseAddress(RetainedObject buffer, nuint flags);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint CVPixelBufferGetBaseAddress(RetainedObject buffer);

    [LibraryImport(CoreVideo)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nuint CVPixelBufferGetBytesPerRow(RetainedObject buffer);
}
