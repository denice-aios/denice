// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The recording's CUDA side: a CUDA context on the GPU behind the compositor's GL context, and a pool of device-only RGBA
/// frames that compositor textures are copied into without waiting. Each copy maps the texture, copies it and unmaps it on
/// the context's own stream, so it runs after the GL work issued before it and ahead of the GL work issued after it, and
/// records an event that says when it is done. A frame is held by its owner until <see cref="ReleaseFrame"/> and by each
/// GStreamer memory that wraps it (<see cref="IGstRecorder.WriteVideo"/>); its storage returns to the pool when the last of
/// them lets go. Frame handles are pooled too: one per pooled frame, made once and handed out again for a later copy.
/// Members are thread-safe; GStreamer's releases arrive on its streaming threads.
/// </summary>
public interface ICudaCapture
{
    /// <summary>
    /// Loads the packaged media runtime under the published directory (once per process), then opens a CUDA context on the
    /// one CUDA device behind the GL context current on this thread, and its copy stream.
    /// </summary>
    /// <param name="baseDirectory">The absolute published application directory holding <c>media/</c>.</param>
    /// <param name="frameCapacity">The most device frames held at once; the pool never grows past it.</param>
    /// <returns>The capture context.</returns>
    /// <exception cref="NotSupportedException">No single CUDA device matches the GL context, the host driver lacks GStreamer's CUDA API, or GStreamer could not make the context.</exception>
    /// <exception cref="InvalidOperationException">A CUDA step failed; the message names it and the driver status.</exception>
    Handle Open(string baseDirectory, int frameCapacity);

    /// <summary>
    /// Queues a copy of a finished GL texture into a free pooled frame, without waiting. The texture is registered with CUDA
    /// on its first copy; a different texture replaces the registration only while no copy runs.
    /// </summary>
    /// <param name="capture">The capture context.</param>
    /// <param name="texture">The GL texture name.</param>
    /// <param name="width">The texture's width in pixels.</param>
    /// <param name="height">The texture's height in pixels.</param>
    /// <param name="slot">The recording slot the frame is for, shown by <see cref="DescribeHeldFrames"/>.</param>
    /// <returns>The frame, owned by the caller until <see cref="ReleaseFrame"/>; being written until <see cref="IsCopied"/>.</returns>
    /// <exception cref="InvalidOperationException">All frames are held, a CUDA step failed, or an earlier failure needs cleanup first.</exception>
    Handle CopyTexture(Handle capture, uint texture, int width, int height, long slot);

    /// <summary>Asks, without waiting, whether a frame's copy is done.</summary>
    /// <param name="frame">A frame <see cref="CopyTexture"/> returned.</param>
    /// <returns>Whether the copy is done.</returns>
    /// <exception cref="InvalidOperationException">The copy failed; the message has the driver status.</exception>
    bool IsCopied(Handle frame);

    /// <summary>
    /// Drops the caller's hold on a frame. Its storage goes back to the pool now, or when GStreamer's last memory wrapping it
    /// is released. The handle must not be used after this call: the pool may return the same handle for a later copy.
    /// </summary>
    /// <param name="frame">A frame <see cref="CopyTexture"/> returned.</param>
    void ReleaseFrame(Handle frame);

    /// <summary>Gets the frames held now, by the caller or by GStreamer, copies still running included.</summary>
    /// <param name="capture">The capture context.</param>
    /// <returns>The count.</returns>
    int OutstandingFrames(Handle capture);

    /// <summary>Describes the held frames, oldest slot first, as <c>slot x GStreamer-references</c> pairs, for diagnostics.</summary>
    /// <param name="capture">The capture context.</param>
    /// <returns>The text.</returns>
    string DescribeHeldFrames(Handle capture);

    /// <summary>
    /// Unregisters the texture, frees the pool, destroys the events and the stream and releases the context. No GL context
    /// needs to be current. A failure leaves them retained. Later calls do nothing.
    /// </summary>
    /// <param name="capture">The capture context.</param>
    /// <exception cref="InvalidOperationException">Frames are still held, the context stack failed earlier, or a CUDA step failed.</exception>
    void Close(Handle capture);
}
