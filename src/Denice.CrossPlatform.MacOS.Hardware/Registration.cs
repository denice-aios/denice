// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

namespace Denice.CrossPlatform.MacOS.Native.Hardware;

/// <summary>
/// Registers the macOS hardware adapters this assembly holds: the Metal GPU window and its renderer probe, and the
/// AVFoundation video writer with its pixel buffers and AAC input. Each adapter keeps no per-window or per-recording state:
/// that is the plain state its callers keep (<see cref="MetalWindowState"/>, <see cref="VideoWriterState"/>,
/// <see cref="PixelBufferState"/>, <see cref="AudioInputState"/>). The macOS <c>PlatformServices.Register</c> calls it.
/// </summary>
public static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IMetalWindow>(_ => new MetalWindow());
        r.Shared<IMetalRendererProbe>(_ => new MetalRendererProbe());
        r.Shared<IVideoWriter>(_ => new VideoWriter());
        r.Shared<IPixelBuffer>(_ => new PixelBuffer());
        r.Shared<IAudioInput>(_ => new AudioInput());
    }
}
