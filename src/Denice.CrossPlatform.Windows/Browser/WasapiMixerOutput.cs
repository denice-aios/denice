// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows mixer output (production-audio-core): a shared-mode, event-driven WASAPI stream on the default render
/// endpoint, opened through DENICE's own ole32 CoCreateInstance, which never goes through libcef.dll's redirected slot.
/// The fixed 48 kHz float stereo format is converted by the audio engine (AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM with
/// SRC_DEFAULT_QUALITY). One high-priority thread opens the stream, renders every cycle and closes it; when the default
/// render endpoint changes or the stream's device is invalidated, it reopens the stream on the new default. A failure
/// after the first cycle is reported through the mixer and the output keeps trying the default endpoint. The render it
/// pulls is handed to its thread at start and lives only on that thread's stack; the device enumerator, the COM runtime
/// and the clock come from the lookup.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "S3869", Justification = "IAudioClient::SetEventHandle takes the raw event handle; this output owns the event and disposes it only after its thread has stopped and released every stream.")]
internal sealed partial class WasapiMixerOutput : IMixerOutput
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
    private readonly Signals _signals = new();
    private readonly float[] _left = new float[MixerCore.MaximumCycleFrames];
    private readonly float[] _right = new float[MixerCore.MaximumCycleFrames];
    private Thread? _thread;
    private Exception? _startFailure;
    private volatile bool _stopping;
    private long _cycles;
    private long _reopened;
    private bool _endpointFailureReported;

    /// <summary>Initializes a new instance of the <see cref="WasapiMixerOutput"/> class.</summary>
    /// <remarks>A failure after the first cycle is recorded in the render's audio recorder (the run's first audio failure).</remarks>
    internal WasapiMixerOutput()
    {
    }

    /// <summary>Gets the cycles rendered so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <summary>Gets the times the stream was reopened on a new default endpoint.</summary>
    internal long Reopened => Interlocked.Read(ref _reopened);

    /// <inheritdoc />
    /// <remarks>The output paces itself on the lookup's clock, so <paramref name="clock"/> is only checked.</remarks>
    public void Start(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_thread is not null)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        // Restartable: each start begins a new run of the output's thread with its own counts and failures.
        _stopping = false;
        Volatile.Write(ref _startFailure, null);
        Interlocked.Exchange(ref _cycles, 0);
        Interlocked.Exchange(ref _reopened, 0);
        _endpointFailureReported = false;
        _signals.DefaultChanged = false;
        _ = _signals.Wake.Reset();
        _thread = new Thread(Run) { IsBackground = true, Name = "DENICE browser audio output", Priority = ThreadPriority.Highest };
        _thread.Start(render);
        try
        {
            MixerOutputStart.WaitForFirstCycle(StartedCycles, ServiceLookup.Get<TimeProvider>());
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
        _ = _signals.Wake.Set();
        _thread.Join();
        _thread = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        _signals.Wake.Dispose();
    }

    /// <summary>Creates DENICE's own enumerator of the system's audio endpoints, through ole32's CoCreateInstance.</summary>
    /// <returns>The enumerator, released by its wrapper.</returns>
    /// <exception cref="AudioDeviceException">CoCreateInstance failed.</exception>
    internal static IMMDeviceEnumerator CreateSystemEnumerator()
    {
        Guid clsid = WindowsAudioRedirection.DeviceEnumerator;
        Guid iid = typeof(IMMDeviceEnumerator).GUID;
        int status = ServiceLookup.Get<IComRuntime>().CreateInstance(in clsid, 0, ComNative.AllContexts, in iid, out nint enumerator);
        if (status != ComNative.Ok)
        {
            throw new AudioDeviceException(string.Create(CultureInfo.InvariantCulture, $"CoCreateInstance(MMDeviceEnumerator) failed with 0x{status:x8}."));
        }

        IMMDeviceEnumerator wrapped = ComNative.Take<IMMDeviceEnumerator>(enumerator);
        return wrapped;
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

    /// <summary>Gets a cycle's output time: now plus the frames still queued ahead of it.</summary>
    /// <param name="timestamp">The clock's timestamp now.</param>
    /// <param name="frequency">The clock's timestamp frequency.</param>
    /// <param name="queuedFrames">The frames the device will play before this cycle.</param>
    /// <returns>The output time in host nanoseconds.</returns>
    internal static long OutputNanoseconds(long timestamp, long frequency, uint queuedFrames) =>
        FrameClock.Nanoseconds(timestamp, frequency) + (queuedFrames * 1_000_000_000L / MixerCore.SampleRate);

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

    // The thread's start argument is the render: it is held only on this thread's stack, for as long as the thread runs.
    private void Run(object? start)
    {
        var render = (IMixerRender)start!;
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        IMMDeviceEnumerator? enumerator = null;
        nint notifications = 0;
        Stream? stream = null;
        int apartment = com.InitializeMultithreaded();
        try
        {
            if (apartment < 0)
            {
                throw new AudioDeviceException(string.Create(CultureInfo.InvariantCulture, $"CoInitializeEx failed with 0x{apartment:x8}."));
            }

            enumerator = ServiceLookup.Get<DeviceEnumeratorMaker>()();
            notifications = com.Expose(new DefaultDeviceNotifications(_signals), typeof(IMMNotificationClient).GUID);
            _ = enumerator.RegisterEndpointNotificationCallback(notifications);
            stream = Stream.Open(enumerator, _signals.Wake.SafeWaitHandle.DangerousGetHandle());
            RenderUntilStopped(render, enumerator, ref stream);
        }
        catch (Exception error) when (render.Failures.Record(CallbackSites.MixerRender, error))
        {
            // Recorded for the main thread; before the first cycle the failure also ends Start with its cause.
            if (Cycles == 0)
            {
                Volatile.Write(ref _startFailure, error);
            }
        }
        finally
        {
            stream?.Dispose();
            if (enumerator is not null && notifications != 0)
            {
                _ = enumerator.UnregisterEndpointNotificationCallback(notifications);
            }

            _ = com.Release(notifications);
            ReleaseWrapper(enumerator);
            if (apartment >= 0)
            {
                com.Uninitialize();
            }
        }
    }

    // Stop is seen in one place only, right after the wait it wakes: Stop sets the stopping flag and then the event, so a
    // Stop that lands while a cycle is being filled or a stream reopened is seen on the very next wait, which returns at
    // once. A second check at the top of the loop would only split the same exit between two places by thread timing.
    private void RenderUntilStopped(IMixerRender render, IMMDeviceEnumerator enumerator, ref Stream? stream)
    {
        while (true)
        {
            bool signalled = _signals.Wake.WaitOne(RetryMilliseconds);
            if (_stopping)
            {
                return;
            }

            if (_signals.DefaultChanged || stream is null)
            {
                _signals.DefaultChanged = false;
                stream?.Dispose();
                stream = Reopen(render, enumerator);
                continue;
            }

            int status = signalled ? FillCycle(render, stream) : ComNative.Ok;
            if (status != ComNative.Ok)
            {
                // AUDCLNT_E_DEVICE_INVALIDATED and every other stream failure: reopen on the current default endpoint.
                ReportEndpointFailure(render, string.Create(CultureInfo.InvariantCulture, $"the stream failed with 0x{status:x8}"));
                stream.Dispose();
                stream = Reopen(render, enumerator);
            }
        }
    }

    private Stream? Reopen(IMixerRender render, IMMDeviceEnumerator enumerator)
    {
        try
        {
            Stream reopened = Stream.Open(enumerator, _signals.Wake.SafeWaitHandle.DangerousGetHandle());
            Interlocked.Increment(ref _reopened);
            return reopened;
        }
        catch (InvalidOperationException error)
        {
            ReportEndpointFailure(render, error.Message);
            return null;
        }
    }

    private void ReportEndpointFailure(IMixerRender render, string reason)
    {
        if (!_endpointFailureReported)
        {
            _endpointFailureReported = true;
            _ = render.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("The Windows audio output lost its render endpoint (" + reason + "); it keeps reopening the default endpoint."));
        }
    }

    private int FillCycle(IMixerRender render, Stream stream)
    {
        int status = stream.Client.GetCurrentPadding(out uint padding);
        if (status != ComNative.Ok)
        {
            return status;
        }

        int frames = FreeFrames(stream.BufferFrames, padding);
        if (frames == 0)
        {
            return ComNative.Ok;
        }

        status = stream.Renderer.GetBuffer((uint)frames, out nint data);
        if (status != ComNative.Ok)
        {
            return status;
        }

        Span<float> stereo = ServiceLookup.Get<IComRuntime>().Borrow<float>(data, frames * 2);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        uint queued = padding;
        for (int offset = 0; offset < frames; offset += MixerCore.MaximumCycleFrames)
        {
            int count = Math.Min(MixerCore.MaximumCycleFrames, frames - offset);
            Span<float> left = _left.AsSpan(0, count);
            Span<float> right = _right.AsSpan(0, count);
            render.RenderCycle(left, right, OutputNanoseconds(clock.GetTimestamp(), clock.TimestampFrequency, queued));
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
                Check(enumerator.GetDefaultAudioEndpoint(Render, Console, out nint pointer), "IMMDeviceEnumerator::GetDefaultAudioEndpoint");
                device = ComNative.Take<IMMDevice>(pointer);
                Check(device.Activate(typeof(IAudioClient).GUID, ComNative.AllContexts, 0, out pointer), "IMMDevice::Activate(IAudioClient)");
                client = ComNative.Take<IAudioClient>(pointer);
                Initialize(client);
                Check(client.GetBufferSize(out uint bufferFrames), "IAudioClient::GetBufferSize");
                Check(client.SetEventHandle(wake), "IAudioClient::SetEventHandle");
                Check(client.GetService(typeof(IAudioRenderClient).GUID, out pointer), "IAudioClient::GetService(IAudioRenderClient)");
                renderer = ComNative.Take<IAudioRenderClient>(pointer);
                Check(renderer.GetBuffer(bufferFrames, out _), "IAudioRenderClient::GetBuffer");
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

        // Shared mode, event driven, 48 kHz float stereo converted by the engine; the format is CoTaskMem for the call.
        private static void Initialize(IAudioClient client)
        {
            nint format = ComNative.TaskFormat(MixerCore.SampleRate, 2, 32, floating: true);
            try
            {
                Check(client.Initialize(SharedMode, EventCallback | AutoConvertPcm | SourceDefaultQuality, BufferDuration, 0, format, 0), "IAudioClient::Initialize");
            }
            finally
            {
                ServiceLookup.Get<IComRuntime>().FreeTaskMemory(format);
            }
        }

        private static void Check(int status, string call)
        {
            if (status != ComNative.Ok)
            {
                throw new AudioDeviceException(string.Create(CultureInfo.InvariantCulture, $"{call} failed with 0x{status:x8}."));
            }
        }
    }

    /// <summary>What the output's thread waits on: its wake event, and whether the default render endpoint changed.</summary>
    private sealed class Signals
    {
        private volatile bool _defaultChanged;

        /// <summary>Gets the event the stream signals every period, and Stop and an endpoint change signal.</summary>
        internal EventWaitHandle Wake { get; } = new(false, EventResetMode.AutoReset);

        /// <summary>Gets or sets a value indicating whether the default render endpoint changed since the stream opened.</summary>
        internal bool DefaultChanged
        {
            get => _defaultChanged;
            set => _defaultChanged = value;
        }
    }

    /// <summary>Wakes the output's thread to reopen its stream when the default render endpoint changes.</summary>
    /// <param name="signals">The output thread's signals.</param>
    [GeneratedComClass]
    private sealed partial class DefaultDeviceNotifications(Signals signals) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(nint deviceId, uint state) => ComNative.Ok;

        public int OnDeviceAdded(nint deviceId) => ComNative.Ok;

        public int OnDeviceRemoved(nint deviceId) => ComNative.Ok;

        public int OnDefaultDeviceChanged(int flow, int role, nint deviceId)
        {
            if (flow == Render && role == Console)
            {
                signals.DefaultChanged = true;
                _ = signals.Wake.Set();
            }

            return ComNative.Ok;
        }

        public int OnPropertyValueChanged(nint deviceId, nint key) => ComNative.Ok;
    }
}
