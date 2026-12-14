// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.CrossPlatform.Linux.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A recording CUDA context a Linux test opens on its graphics the way the encoder does (the window's GL context made
/// current, then the context with the encoder's frame capacity), disposed when the test's scope ends; a test that checks the
/// teardown reads <see cref="LinuxCudaContext.CleanupFailure"/> afterwards.
/// </summary>
internal sealed class OpenCuda : IDisposable
{
    /// <summary>Initializes a new instance of the <see cref="OpenCuda"/> class.</summary>
    /// <param name="graphics">The window's GPU context.</param>
    internal OpenCuda(LinuxGpuContext graphics) => Context = Create(graphics);

    /// <summary>Gets the opened context.</summary>
    internal LinuxCudaContext Context { get; }

    /// <inheritdoc />
    public void Dispose() => Context.Dispose();

    /// <summary>Opens a recording CUDA context on the graphics, as the encoder does; the caller disposes it.</summary>
    /// <param name="graphics">The window's GPU context.</param>
    /// <returns>The context.</returns>
    internal static LinuxCudaContext Create(LinuxGpuContext graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        graphics.MakeCurrent();
        return LinuxCudaContext.Create(LinuxVideoEncoder.MaximumOutstandingFrames);
    }
}
