// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows mixer output (production-audio-core): a shared-mode, event-driven stream on the default render endpoint
/// (<see cref="IRenderEndpoint"/>, the native library's WASAPI client, which opens it through DENICE's own enumerator and
/// never through libcef.dll's redirected slot). The fixed 48 kHz float stereo format is converted by the audio engine. One
/// high-priority thread joins the multithreaded apartment (<see cref="IComApartment"/>), opens the stream, renders every
/// cycle and closes it; when the default render endpoint changes or the stream fails, it reopens the stream on the new
/// default. A failure after the first cycle is reported through the mixer as an <see cref="AudioDeviceException"/> and the
/// output keeps trying the default endpoint. The render it pulls is handed to its thread at start and lives only on that
/// thread's stack; the endpoint, the apartment and the clock come from the lookup.
/// </summary>
internal sealed class WasapiMixerOutput : IMixerOutput
{
    private const int RetryMilliseconds = 200;
    private readonly Signals _signals = new();
    private float[] _left = new float[IMixer.MaximumCycleFrames];
    private float[] _right = new float[IMixer.MaximumCycleFrames];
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
    public void Open(IMixerRender render, TimeProvider clock)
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
            Close();
            throw;
        }
    }

    /// <inheritdoc />
    public void Close()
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
        Close();
        _signals.Wake.Dispose();
    }

    /// <summary>Gets a cycle's output time: now plus the frames still queued ahead of it.</summary>
    /// <param name="timestamp">The clock's timestamp now.</param>
    /// <param name="frequency">The clock's timestamp frequency.</param>
    /// <param name="queuedFrames">The frames the device will play before this cycle.</param>
    /// <returns>The output time in host nanoseconds.</returns>
    internal static long OutputNanoseconds(long timestamp, long frequency, uint queuedFrames) =>
        FrameClock.Nanoseconds(timestamp, frequency) + (queuedFrames * 1_000_000_000L / IMixer.SampleRate);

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
        IRenderEndpoint endpoint = ServiceLookup.Get<IRenderEndpoint>();
        IDisposable? apartment = null;
        IDisposable? watch = null;
        IRenderOutput? stream = null;
        try
        {
            if (!ServiceLookup.Get<IComApartment>().TryJoinMultithreaded(out apartment, out ComFailure failure)
                || !endpoint.TryWatchDefault(_signals.EndpointChanged, out watch, out failure)
                || !endpoint.TryOpen(IMixer.SampleRate, _signals.Wake, out stream, out failure))
            {
                throw new AudioDeviceException(failure.Describe());
            }

            RenderUntilStopped(render, endpoint, ref stream);
        }
        catch (Exception error) when (render.Failures.Record(CallbackSites.MixerRender, error))
        {
            // Recorded for the main thread; before the first cycle the failure also ends Open with its cause.
            if (Cycles == 0)
            {
                Volatile.Write(ref _startFailure, error);
            }
        }
        finally
        {
            stream?.Dispose();
            watch?.Dispose();
            apartment?.Dispose();
        }
    }

    // Close is seen in one place only, right after the wait it wakes: Close sets the stopping flag and then the event, so a
    // Close that lands while a cycle is being filled or a stream reopened is seen on the very next wait, which returns at
    // once. A second check at the top of the loop would only split the same exit between two places by thread timing.
    private void RenderUntilStopped(IMixerRender render, IRenderEndpoint endpoint, ref IRenderOutput? stream)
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
                stream = Reopen(render, endpoint);
                continue;
            }

            if (signalled && FillCycle(render, stream) is { } failure)
            {
                // AUDCLNT_E_DEVICE_INVALIDATED and every other stream failure: reopen on the current default endpoint.
                ReportEndpointFailure(render, string.Create(CultureInfo.InvariantCulture, $"the stream failed with 0x{failure.Status:x8}"));
                stream.Dispose();
                stream = Reopen(render, endpoint);
            }
        }
    }

    private IRenderOutput? Reopen(IMixerRender render, IRenderEndpoint endpoint)
    {
        if (endpoint.TryOpen(IMixer.SampleRate, _signals.Wake, out IRenderOutput? reopened, out ComFailure failure))
        {
            Interlocked.Increment(ref _reopened);
            return reopened;
        }

        ReportEndpointFailure(render, failure.Describe());
        return null;
    }

    private void ReportEndpointFailure(IMixerRender render, string reason)
    {
        if (!_endpointFailureReported)
        {
            _endpointFailureReported = true;
            _ = render.Failures.Record(CallbackSites.MixerRender, new AudioDeviceException("The Windows audio output lost its render endpoint (" + reason + "); it keeps reopening the default endpoint."));
        }
    }

    // Measures the stream's free part, renders it cycle by cycle and writes it; the failure, when the stream failed.
    private ComFailure? FillCycle(IMixerRender render, IRenderOutput stream)
    {
        if (!stream.TryMeasure(out RenderSpace space, out ComFailure failure))
        {
            return failure;
        }

        int frames = space.Free;
        if (frames == 0)
        {
            return null;
        }

        if (_left.Length < frames)
        {
            _left = new float[frames];
            _right = new float[frames];
        }

        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        uint queued = (uint)space.Queued;
        for (int offset = 0; offset < frames; offset += IMixer.MaximumCycleFrames)
        {
            int count = Math.Min(IMixer.MaximumCycleFrames, frames - offset);
            render.RenderCycle(_left.AsSpan(offset, count), _right.AsSpan(offset, count), OutputNanoseconds(clock.GetTimestamp(), clock.TimestampFrequency, queued));
            queued += (uint)count;
            Interlocked.Increment(ref _cycles);
        }

        return stream.TryWrite(_left.AsSpan(0, frames), _right.AsSpan(0, frames), out failure) ? null : failure;
    }

    /// <summary>What the output's thread waits on: its wake event, and whether the default render endpoint changed.</summary>
    private sealed class Signals
    {
        private volatile bool _defaultChanged;

        /// <summary>Gets the event the stream signals every period, and Close and an endpoint change signal.</summary>
        internal EventWaitHandle Wake { get; } = new(false, EventResetMode.AutoReset);

        /// <summary>Gets or sets a value indicating whether the default render endpoint changed since the stream opened.</summary>
        internal bool DefaultChanged
        {
            get => _defaultChanged;
            set => _defaultChanged = value;
        }

        /// <summary>Wakes the output's thread to reopen its stream: the default render endpoint changed.</summary>
        internal void EndpointChanged()
        {
            DefaultChanged = true;
            _ = Wake.Set();
        }
    }
}
