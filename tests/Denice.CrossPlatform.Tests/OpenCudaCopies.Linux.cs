// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>A Linux test's copies of an owned texture into a recording CUDA context, at the texture's size and no slot.</summary>
internal static class OpenCudaCopies
{
    /// <summary>Queues a copy of the texture, as the encoder does before it knows the slot.</summary>
    /// <param name="cuda">The recording CUDA context.</param>
    /// <param name="texture">The texture.</param>
    /// <returns>The device frame.</returns>
    internal static LinuxCudaContext.DeviceFrame CopyTexture(this LinuxCudaContext cuda, LinuxOwnedTexture texture)
    {
        ArgumentNullException.ThrowIfNull(cuda);
        ArgumentNullException.ThrowIfNull(texture);
        return cuda.CopyTexture(texture.Texture, texture.Width, texture.Height, -1);
    }
}
