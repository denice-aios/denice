// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The recording's CUDA context that <see cref="ICudaCapture.Open"/> opened, with its copy stream and its pool of device
/// frames. Whoever holds it owns it: disposing it unregisters the texture, frees the pool, destroys the events and the
/// stream and releases the context; no GL context needs to be current. Disposing never throws: a failure, disposing while
/// frames are still held included, leaves them retained and is recorded as <see cref="CleanupFailure"/>, which the owner
/// reads after disposing. Later calls do nothing once a teardown succeeded. Members are thread-safe.
/// </summary>
public interface ICudaRecordingContext : IDisposable
{
    /// <summary>Gets why the last teardown failed, or <see langword="null"/> when none has failed or the last one succeeded.</summary>
    Exception? CleanupFailure { get; }

    /// <summary>Gets the frames held now, by the caller or by GStreamer, copies still running included.</summary>
    int OutstandingFrames { get; }

    /// <summary>Describes the held frames, oldest slot first, as <c>slot x GStreamer-references</c> pairs, for diagnostics.</summary>
    /// <returns>The text.</returns>
    string DescribeHeldFrames();
}
