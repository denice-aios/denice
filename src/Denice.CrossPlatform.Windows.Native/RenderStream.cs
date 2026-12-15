// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// One open output stream on the default render endpoint (<see cref="RenderEndpoint"/>): the device, its client and render
/// client, the buffer size, and the reference to the wake event's handle the client signals, held until the stream is
/// disposed. Disposing it stops the client and releases everything, once. Made only by <see cref="RenderEndpoint"/>.
/// </summary>
internal sealed class RenderStream : IRenderOutput
{
    private readonly IMMDevice _device;
    private readonly IAudioClient _client;
    private readonly IAudioRenderClient _renderer;
    private readonly uint _bufferFrames;
    private SafeHandleMarshaller<SafeWaitHandle>.ManagedToUnmanagedIn _wake;
    private bool _closed;

    /// <summary>Initializes a new instance of the <see cref="RenderStream"/> class.</summary>
    /// <param name="device">The device.</param>
    /// <param name="client">The started client.</param>
    /// <param name="renderer">The client's render client.</param>
    /// <param name="bufferFrames">The buffer size in frames.</param>
    /// <param name="wake">The reference to the wake event's handle the client signals.</param>
    internal RenderStream(IMMDevice device, IAudioClient client, IAudioRenderClient renderer, uint bufferFrames, SafeHandleMarshaller<SafeWaitHandle>.ManagedToUnmanagedIn wake)
    {
        _device = device;
        _client = client;
        _renderer = renderer;
        _bufferFrames = bufferFrames;
        _wake = wake;
    }

    /// <inheritdoc />
    public bool TryMeasure(out RenderSpace space, out ComFailure failure)
    {
        int status = _client.GetCurrentPadding(out uint padding);
        if (status != ComNative.Ok)
        {
            space = default;
            failure = new ComFailure("IAudioClient::GetCurrentPadding", status);
            return false;
        }

        space = new RenderSpace(RenderEndpoint.FreeFrames(_bufferFrames, padding), (int)padding);
        failure = default;
        return true;
    }

    /// <inheritdoc />
    public bool TryWrite(ReadOnlySpan<float> left, ReadOnlySpan<float> right, out ComFailure failure)
    {
        failure = default;
        int frames = Math.Min(left.Length, right.Length);
        if (frames == 0)
        {
            return true;
        }

        int status = _renderer.GetBuffer((uint)frames, out nint data);
        if (status != ComNative.Ok)
        {
            failure = new ComFailure("IAudioRenderClient::GetBuffer", status);
            return false;
        }

        RenderEndpoint.Interleave(left, right, ServiceLookup.Get<IComRuntime>().Borrow<float>(data, frames * 2));
        status = _renderer.ReleaseBuffer((uint)frames, 0);
        if (status != ComNative.Ok)
        {
            failure = new ComFailure("IAudioRenderClient::ReleaseBuffer", status);
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _ = _client.Stop();
        ComNative.FinalRelease(_renderer);
        ComNative.FinalRelease(_client);
        ComNative.FinalRelease(_device);
        _wake.Free();
    }
}
