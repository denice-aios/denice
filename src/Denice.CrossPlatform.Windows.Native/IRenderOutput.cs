// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// One started output stream on the default render endpoint (<see cref="IRenderEndpoint.TryOpen"/>). It signals the wake
/// event it was opened with once per device period and holds a reference to that event's handle until it is disposed.
/// Disposing it stops the stream and releases it; a second dispose does nothing. Every member runs on the thread that
/// opened it.
/// </summary>
public interface IRenderOutput : IDisposable
{
    /// <summary>Measures the stream buffer: the frames free to write now and the frames still queued ahead of them.</summary>
    /// <param name="space">The free and queued frames.</param>
    /// <param name="failure">The failure (such as <c>AUDCLNT_E_DEVICE_INVALIDATED</c>), when not measured.</param>
    /// <returns>Whether the buffer was measured.</returns>
    bool TryMeasure(out RenderSpace space, out ComFailure failure);

    /// <summary>Writes planar stereo into the stream, interleaved, and releases it to the device.</summary>
    /// <param name="left">The left channel; at most the free frames <see cref="TryMeasure"/> reported.</param>
    /// <param name="right">The right channel, as long as <paramref name="left"/>.</param>
    /// <param name="failure">The failure, when not written.</param>
    /// <returns>Whether the frames were written.</returns>
    bool TryWrite(ReadOnlySpan<float> left, ReadOnlySpan<float> right, out ComFailure failure);
}
