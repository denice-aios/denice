// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows mixer output (production-audio-core): a shared-mode, event-driven WASAPI stream on the default render
/// endpoint, opened through DENICE's own ole32 CoCreateInstance, which never goes through libcef.dll's redirected slot.
/// The fixed 48 kHz float stereo format is converted by the audio engine (AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM with
/// SRC_DEFAULT_QUALITY). One high-priority thread opens the stream, renders every cycle and closes it; when the default
/// render endpoint changes or the stream's device is invalidated, it reopens the stream on the new default. A failure
/// after the first cycle is reported through the mixer and the output keeps trying the default endpoint.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio output: WASAPI buffers and formats are unmanaged.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "The render thread must not end the process on a device failure; the failure is reported through the mixer.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "S3869", Justification = "IAudioClient::SetEventHandle takes the raw event handle; this output owns the event and disposes it only after its thread has stopped and released every stream.")]
internal sealed unsafe partial class WasapiMixerOutput : IMixerOutput
{
    private const int Render = 0;
    private const int Console = 0;
    private const int SharedMode = 0;
    private const uint EventCallback = 0x00040000;
    private const uint AutoConvertPcm = 0x80000000;
    private const uint SourceDefaultQuality = 0x08000000;
    private const uint SilentBuffer = 0x2;
    private const long BufferDuration = 200_000;
    private const int RetryMilliseconds = 200;
    private readonly Func<IMMDeviceEnumerator> _createEnumerator;
    private readonly Action<string> _fail;
    private readonly EventWaitHandle _wake = new(false, EventResetMode.AutoReset);
    private readonly float[] _left = new float[MixerCore.MaximumCycleFrames];
    private readonly float[] _right = new float[MixerCore.MaximumCycleFrames];
    private Thread? _thread;
    private IMixerRender? _render;
    private TimeProvider? _clock;
    private Exception? _startFailure;
    private volatile bool _stopping;
    private volatile bool _defaultChanged;
    private long _cycles;
    private long _reopened;
    private bool _endpointFailureReported;

    /// <summary>Initializes a new instance of the <see cref="WasapiMixerOutput"/> class.</summary>
    /// <param name="createEnumerator">Creates the device enumerator on the output's thread.</param>
    /// <param name="fail">Reports a failure after the first cycle (the mixer's first audio failure).</param>
    internal WasapiMixerOutput(Func<IMMDeviceEnumerator> createEnumerator, Action<string> fail)
    {
        _createEnumerator = createEnumerator ?? throw new ArgumentNullException(nameof(createEnumerator));
        _fail = fail ?? throw new ArgumentNullException(nameof(fail));
    }

    /// <summary>Gets the cycles rendered so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <summary>Gets the times the stream was reopened on a new default endpoint.</summary>
    internal long Reopened => Interlocked.Read(ref _reopened);

    /// <inheritdoc />
    public void Start(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_thread is not null)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        _render = render;
        _clock = clock;
        _stopping = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "DENICE browser audio output", Priority = ThreadPriority.Highest };
        _thread.Start();
        try
        {
            MixerOutputStart.WaitForFirstCycle(StartedCycles, clock);
        }
        catch
        {
            Stop();
            throw;
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (_thread is null)
        {
            return;
        }

        _stopping = true;
        _ = _wake.Set();
        _thread.Join();
        _thread = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        _wake.Dispose();
    }

    /// <summary>Creates the output on the system's default render endpoint.</summary>
    /// <param name="fail">Reports a failure after the first cycle.</param>
    /// <returns>The stopped output.</returns>
    internal static WasapiMixerOutput Create(Action<string> fail) => new(CreateSystemEnumerator, fail);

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

    /// <summary>Gets a cycle's output time: now plus the frames still queued ahead of it.</summary>
    /// <param name="timestamp">The clock's timestamp now.</param>
    /// <param name="frequency">The clock's timestamp frequency.</param>
    /// <param name="queuedFrames">The frames the device will play before this cycle.</param>
    /// <returns>The output time in host nanoseconds.</returns>
    internal static long OutputNanoseconds(long timestamp, long frequency, uint queuedFrames) =>
        (long)(timestamp * (1_000_000_000.0 / frequency)) + (queuedFrames * 1_000_000_000L / MixerCore.SampleRate);

    private static IMMDeviceEnumerator CreateSystemEnumerator()
    {
        Guid clsid = WindowsAudioRedirection.DeviceEnumerator;
        Guid iid = typeof(IMMDeviceEnumerator).GUID;
        nint enumerator = 0;
        int status = ComNative.CoCreateInstance(&clsid, 0, ComNative.AllContexts, &iid, &enumerator);
        if (status != ComNative.Ok)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"CoCreateInstance(MMDeviceEnumerator) failed with 0x{status:x8}."));
        }

        IMMDeviceEnumerator wrapped = ComNative.Wrap<IMMDeviceEnumerator>(enumerator);
        _ = ComNative.Release(enumerator);
        return wrapped;
    }

    private static void ReleaseWrapper(object? wrapper)
    {
        if (wrapper is ComObject com)
        {
            com.FinalRelease();
        }
    }

    private long StartedCycles()
    {
        if (Volatile.Read(ref _startFailure) is { } failure)
        {
            throw new InvalidOperationException("The Windows audio output could not start on the default render endpoint: " + failure.Message, failure);
        }

        return Cycles;
    }

    private void Run()
    {
        IMMDeviceEnumerator? enumerator = null;
        nint notifications = 0;
        Stream? stream = null;
        int apartment = ComNative.InitializeMultithreaded();
        try
        {
            if (apartment < 0)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"CoInitializeEx failed with 0x{apartment:x8}."));
            }

            enumerator = _createEnumerator();
            notifications = ComNative.Expose(new DefaultDeviceNotifications(this), typeof(IMMNotificationClient).GUID);
            _ = enumerator.RegisterEndpointNotificationCallback(notifications);
            stream = Stream.Open(enumerator, _wake.SafeWaitHandle.DangerousGetHandle());
            RenderUntilStopped(enumerator, ref stream);
        }
        catch (Exception error)
        {
            if (Cycles == 0)
            {
                Volatile.Write(ref _startFailure, error);
            }
            else
            {
                _fail("The Windows audio output failed: " + error.Message);
            }
        }
        finally
        {
            stream?.Dispose();
            if (enumerator is not null && notifications != 0)
            {
                _ = enumerator.UnregisterEndpointNotificationCallback(notifications);
            }

            _ = ComNative.Release(notifications);
            ReleaseWrapper(enumerator);
            if (apartment >= 0)
            {
                ComNative.Uninitialize();
            }
        }
    }

    private void RenderUntilStopped(IMMDeviceEnumerator enumerator, ref Stream? stream)
    {
        while (!_stopping)
        {
            bool signalled = _wake.WaitOne(RetryMilliseconds);
            if (_stopping)
            {
                return;
            }

            if (_defaultChanged || stream is null)
            {
                _defaultChanged = false;
                stream?.Dispose();
                stream = Reopen(enumerator);
                continue;
            }

            int status = signalled ? FillCycle(stream) : ComNative.Ok;
            if (status != ComNative.Ok)
            {
                // AUDCLNT_E_DEVICE_INVALIDATED and every other stream failure: reopen on the current default endpoint.
                ReportEndpointFailure(string.Create(CultureInfo.InvariantCulture, $"the stream failed with 0x{status:x8}"));
                stream.Dispose();
                stream = Reopen(enumerator);
            }
        }
    }

    private Stream? Reopen(IMMDeviceEnumerator enumerator)
    {
        try
        {
            Stream reopened = Stream.Open(enumerator, _wake.SafeWaitHandle.DangerousGetHandle());
            Interlocked.Increment(ref _reopened);
            return reopened;
        }
        catch (InvalidOperationException error)
        {
            ReportEndpointFailure(error.Message);
            return null;
        }
    }

    private void ReportEndpointFailure(string reason)
    {
        if (!_endpointFailureReported)
        {
            _endpointFailureReported = true;
            _fail("The Windows audio output lost its render endpoint (" + reason + "); it keeps reopening the default endpoint.");
        }
    }

    private int FillCycle(Stream stream)
    {
        uint padding;
        int status = stream.Client.GetCurrentPadding(&padding);
        if (status != ComNative.Ok)
        {
            return status;
        }

        int frames = FreeFrames(stream.BufferFrames, padding);
        if (frames == 0)
        {
            return ComNative.Ok;
        }

        nint data;
        status = stream.Renderer.GetBuffer((uint)frames, &data);
        if (status != ComNative.Ok)
        {
            return status;
        }

        var stereo = new Span<float>((void*)data, frames * 2);
        uint queued = padding;
        for (int offset = 0; offset < frames; offset += MixerCore.MaximumCycleFrames)
        {
            int count = Math.Min(MixerCore.MaximumCycleFrames, frames - offset);
            Span<float> left = _left.AsSpan(0, count);
            Span<float> right = _right.AsSpan(0, count);
            _render!.RenderCycle(left, right, OutputNanoseconds(_clock!.GetTimestamp(), _clock.TimestampFrequency, queued));
            Interleave(left, right, stereo.Slice(offset * 2, count * 2));
            queued += (uint)count;
            Interlocked.Increment(ref _cycles);
        }

        return stream.Renderer.ReleaseBuffer((uint)frames, 0);
    }

    /// <summary>One open WASAPI stream on the default render endpoint.</summary>
    private sealed class Stream : IDisposable
    {
        private readonly IMMDevice _device;

        private Stream(IMMDevice device, IAudioClient client, IAudioRenderClient renderer, uint bufferFrames)
        {
            _device = device;
            Client = client;
            Renderer = renderer;
            BufferFrames = bufferFrames;
        }

        internal IAudioClient Client { get; }

        internal IAudioRenderClient Renderer { get; }

        internal uint BufferFrames { get; }

        public void Dispose()
        {
            _ = Client.Stop();
            ReleaseWrapper(Renderer);
            ReleaseWrapper(Client);
            ReleaseWrapper(_device);
        }

        /// <summary>Opens, prefills with silence and starts a stream on the current default render endpoint.</summary>
        /// <param name="enumerator">DENICE's own device enumerator.</param>
        /// <param name="wake">The event the stream signals every period.</param>
        /// <returns>The started stream.</returns>
        internal static Stream Open(IMMDeviceEnumerator enumerator, nint wake)
        {
            IMMDevice? device = null;
            IAudioClient? client = null;
            IAudioRenderClient? renderer = null;
            try
            {
                nint pointer = 0;
                Check(enumerator.GetDefaultAudioEndpoint(Render, Console, &pointer), "IMMDeviceEnumerator::GetDefaultAudioEndpoint");
                device = Take<IMMDevice>(pointer);
                Guid clientId = typeof(IAudioClient).GUID;
                Check(device.Activate(&clientId, ComNative.AllContexts, 0, &pointer), "IMMDevice::Activate(IAudioClient)");
                client = Take<IAudioClient>(pointer);
                byte* format = stackalloc byte[WaveFormat.ExtensibleSize];
                WaveFormat.WriteExtensible(new Span<byte>(format, WaveFormat.ExtensibleSize), MixerCore.SampleRate, 2, 32, floating: true);
                Check(client.Initialize(SharedMode, EventCallback | AutoConvertPcm | SourceDefaultQuality, BufferDuration, 0, (nint)format, null), "IAudioClient::Initialize");
                uint bufferFrames;
                Check(client.GetBufferSize(&bufferFrames), "IAudioClient::GetBufferSize");
                Check(client.SetEventHandle(wake), "IAudioClient::SetEventHandle");
                Guid rendererId = typeof(IAudioRenderClient).GUID;
                Check(client.GetService(&rendererId, &pointer), "IAudioClient::GetService(IAudioRenderClient)");
                renderer = Take<IAudioRenderClient>(pointer);
                nint data;
                Check(renderer.GetBuffer(bufferFrames, &data), "IAudioRenderClient::GetBuffer");
                Check(renderer.ReleaseBuffer(bufferFrames, SilentBuffer), "IAudioRenderClient::ReleaseBuffer");
                Check(client.Start(), "IAudioClient::Start");
                return new Stream(device, client, renderer, bufferFrames);
            }
            catch
            {
                _ = client?.Stop();
                ReleaseWrapper(renderer);
                ReleaseWrapper(client);
                ReleaseWrapper(device);
                throw;
            }
        }

        private static T Take<T>(nint pointer)
            where T : class
        {
            T wrapped = ComNative.Wrap<T>(pointer);
            _ = ComNative.Release(pointer);
            return wrapped;
        }

        private static void Check(int status, string call)
        {
            if (status != ComNative.Ok)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{call} failed with 0x{status:x8}."));
            }
        }
    }

    /// <summary>Wakes the output's thread to reopen its stream when the default render endpoint changes.</summary>
    /// <param name="owner">The output.</param>
    [GeneratedComClass]
    private sealed partial class DefaultDeviceNotifications(WasapiMixerOutput owner) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(nint deviceId, uint state) => ComNative.Ok;

        public int OnDeviceAdded(nint deviceId) => ComNative.Ok;

        public int OnDeviceRemoved(nint deviceId) => ComNative.Ok;

        public int OnDefaultDeviceChanged(int flow, int role, nint deviceId)
        {
            if (flow == Render && role == Console)
            {
                owner._defaultChanged = true;
                _ = owner._wake.Set();
            }

            return ComNative.Ok;
        }

        public int OnPropertyValueChanged(nint deviceId, nint key) => ComNative.Ok;
    }
}
