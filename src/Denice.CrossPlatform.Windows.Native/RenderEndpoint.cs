// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The <see cref="IRenderEndpoint"/> task: WASAPI's client side of the mixer's output, over the COM runtime owner
/// (<see cref="IComRuntime"/>) and the registered <see cref="DeviceEnumeratorMaker"/> (DENICE's own enumerator of the
/// system's endpoints in production). Each open goes through a fresh enumerator to the current default console render
/// endpoint. It makes no native call of its own. Made only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed class RenderEndpoint : IRenderEndpoint
{
    private const int Render = 0;
    private const int Console = 0;
    private const int SharedMode = 0;
    private const uint EventCallback = 0x00040000;
    private const uint AutoConvertPcm = 0x80000000;
    private const uint SourceDefaultQuality = 0x08000000;
    private const uint SilentBuffer = 0x2;
    private const long BufferDuration = 200_000;

    /// <summary>Initializes a new instance of the <see cref="RenderEndpoint"/> class.</summary>
    internal RenderEndpoint()
    {
    }

    /// <inheritdoc />
    public bool TryWatchDefault(Action changed, [NotNullWhen(true)] out IDisposable? watch, out ComFailure failure)
    {
        ArgumentNullException.ThrowIfNull(changed);
        watch = null;
        if (ServiceLookup.Get<DeviceEnumeratorMaker>()(out failure) is not { } enumerator)
        {
            return false;
        }

        nint notifications = ServiceLookup.Get<IComRuntime>().Expose(new DefaultDeviceNotifications(changed), typeof(IMMNotificationClient).GUID);
        _ = enumerator.RegisterEndpointNotificationCallback(notifications);
        watch = new DefaultDeviceWatch(enumerator, notifications);
        return true;
    }

    /// <inheritdoc />
    public bool TryOpen(int sampleRate, EventWaitHandle wake, [NotNullWhen(true)] out IRenderOutput? stream, out ComFailure failure)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentNullException.ThrowIfNull(wake);
        stream = null;
        if (ServiceLookup.Get<DeviceEnumeratorMaker>()(out failure) is not { } enumerator)
        {
            return false;
        }

        try
        {
            return TryOpen(enumerator, sampleRate, wake, out stream, out failure);
        }
        finally
        {
            ComNative.FinalRelease(enumerator);
        }
    }

    /// <summary>Creates DENICE's own enumerator of the system's audio endpoints, through ole32's CoCreateInstance.</summary>
    /// <param name="failure">The failure, when CoCreateInstance failed.</param>
    /// <returns>The enumerator, released by its wrapper, or <see langword="null"/> on failure.</returns>
    internal static IMMDeviceEnumerator? CreateSystemEnumerator(out ComFailure failure)
    {
        Guid clsid = ComNative.DeviceEnumerator;
        Guid iid = typeof(IMMDeviceEnumerator).GUID;
        int status = ServiceLookup.Get<IComRuntime>().CreateInstance(in clsid, 0, ComNative.AllContexts, in iid, out nint enumerator);
        if (status != ComNative.Ok)
        {
            failure = new ComFailure("CoCreateInstance(MMDeviceEnumerator)", status);
            return null;
        }

        failure = default;
        return ServiceLookup.Get<IComShapes>().Take<IMMDeviceEnumerator>(enumerator);
    }

    /// <summary>Gets the frames a cycle writes: the stream buffer's free part.</summary>
    /// <param name="bufferFrames">The stream buffer's size.</param>
    /// <param name="padding">The frames still queued in it.</param>
    /// <returns>The free frames, zero if the reported padding exceeds the buffer.</returns>
    internal static int FreeFrames(uint bufferFrames, uint padding) => padding >= bufferFrames ? 0 : (int)(bufferFrames - padding);

    /// <summary>Interleaves two planar channels into one stereo buffer.</summary>
    /// <param name="left">The left channel.</param>
    /// <param name="right">The right channel.</param>
    /// <param name="stereo">The interleaved destination, two samples per frame.</param>
    internal static void Interleave(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> stereo)
    {
        int frames = Math.Min(left.Length, right.Length);
        for (int frame = 0; frame < frames; frame++)
        {
            stereo[frame * 2] = left[frame];
            stereo[(frame * 2) + 1] = right[frame];
        }
    }

    private static bool Succeeded(int status, string operation, out ComFailure failure)
    {
        failure = status == ComNative.Ok ? default : new ComFailure(operation, status);
        return status == ComNative.Ok;
    }

    // Opens, prefills with silence and starts a stream on the enumerator's default render endpoint; whatever was opened
    // is released when a step fails.
    private static bool TryOpen(IMMDeviceEnumerator enumerator, int sampleRate, EventWaitHandle wake, [NotNullWhen(true)] out IRenderOutput? stream, out ComFailure failure)
    {
        stream = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioRenderClient? renderer = null;
        var wakeHandle = default(SafeHandleMarshaller<SafeWaitHandle>.ManagedToUnmanagedIn);
        bool referenced = false;
        try
        {
            if (!Succeeded(enumerator.GetDefaultAudioEndpoint(Render, Console, out nint pointer), "IMMDeviceEnumerator::GetDefaultAudioEndpoint", out failure))
            {
                return false;
            }

            device = ServiceLookup.Get<IComShapes>().Take<IMMDevice>(pointer);
            if (!Succeeded(device.Activate(typeof(IAudioClient).GUID, ComNative.AllContexts, 0, out pointer), "IMMDevice::Activate(IAudioClient)", out failure))
            {
                return false;
            }

            client = ServiceLookup.Get<IComShapes>().Take<IAudioClient>(pointer);
            if (!TryInitialize(client, sampleRate, out failure)
                || !Succeeded(client.GetBufferSize(out uint bufferFrames), "IAudioClient::GetBufferSize", out failure))
            {
                return false;
            }

            // The client signals the event's handle until the stream closes, so the stream holds a reference to it.
            wakeHandle.FromManaged(wake.SafeWaitHandle);
            referenced = true;
            if (!Succeeded(client.SetEventHandle(wakeHandle.ToUnmanaged()), "IAudioClient::SetEventHandle", out failure)
                || !Succeeded(client.GetService(typeof(IAudioRenderClient).GUID, out pointer), "IAudioClient::GetService(IAudioRenderClient)", out failure))
            {
                return false;
            }

            renderer = ServiceLookup.Get<IComShapes>().Take<IAudioRenderClient>(pointer);
            if (!TryStart(client, renderer, bufferFrames, out failure))
            {
                return false;
            }

            stream = new RenderStream(device, client, renderer, bufferFrames, wakeHandle);
            return true;
        }
        finally
        {
            if (stream is null)
            {
                _ = client?.Stop();
                ComNative.FinalRelease(renderer);
                ComNative.FinalRelease(client);
                ComNative.FinalRelease(device);
                if (referenced)
                {
                    wakeHandle.Free();
                }
            }
        }
    }

    // Prefills the whole buffer with silence and starts the client.
    private static bool TryStart(IAudioClient client, IAudioRenderClient renderer, uint bufferFrames, out ComFailure failure) =>
        Succeeded(renderer.GetBuffer(bufferFrames, out _), "IAudioRenderClient::GetBuffer", out failure)
        && Succeeded(renderer.ReleaseBuffer(bufferFrames, SilentBuffer), "IAudioRenderClient::ReleaseBuffer", out failure)
        && Succeeded(client.Start(), "IAudioClient::Start", out failure);

    // Shared mode, event driven, float stereo converted by the engine; the format is CoTaskMem for the call.
    private static bool TryInitialize(IAudioClient client, int sampleRate, out ComFailure failure)
    {
        nint format = ServiceLookup.Get<IComShapes>().TaskFormat(sampleRate, 2, 32, floating: true);
        try
        {
            return Succeeded(client.Initialize(SharedMode, EventCallback | AutoConvertPcm | SourceDefaultQuality, BufferDuration, 0, format, 0), "IAudioClient::Initialize", out failure);
        }
        finally
        {
            ServiceLookup.Get<IComRuntime>().FreeTaskMemory(format);
        }
    }
}
