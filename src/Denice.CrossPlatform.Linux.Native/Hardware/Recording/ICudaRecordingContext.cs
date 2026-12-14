// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The recording's CUDA context that <see cref="ICudaCapture.Open"/> opened, with its copy stream and its pool of device
/// frames. Whoever holds it owns it: disposing it unregisters the texture, frees the pool, destroys the events and the
/// stream and releases the context; no GL context needs to be current. A failure leaves them retained, and disposing it
/// while frames are still held throws. Later calls do nothing. Members are thread-safe.
/// </summary>
public interface ICudaRecordingContext : IDisposable
{
    /// <summary>Gets the frames held now, by the caller or by GStreamer, copies still running included.</summary>
    int OutstandingFrames { get; }

    /// <summary>Describes the held frames, oldest slot first, as <c>slot x GStreamer-references</c> pairs, for diagnostics.</summary>
    /// <returns>The text.</returns>
    string DescribeHeldFrames();
}
