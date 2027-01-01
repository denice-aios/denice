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
/// output keeps trying the default endpoint. A start whose first cycle does not come within three seconds fails with the
/// thread's own account (<see cref="StartTrace"/>): how far its first open got and when, what the stream did after it
/// opened, the reopen attempts and the last stream failure. The render it pulls is handed to its thread at start and
/// lives only on that thread's stack; the endpoint, the apartment and the clock come from the lookup.
/// </summary>
internal sealed class WasapiMixerOutput : IMixerOutput
{
    private const int RetryMilliseconds = 200;
    private readonly Signals _signals = new();
    private readonly StartTrace _trace = new();
    private float[] _left = new float[IMixer.MaximumCycleFrames];
    private float[] _right = new float[IMixer.MaximumCycleFrames];
    private Thread? _thread;
    private Exception? _startFailure;
    private volatile bool _stopping;
    private long _cycles;
    private long _reopened;
    private long _acceptedFrames;
    private bool _endpointFailureReported;
    private long _placementOrigin = long.MinValue;
    private long _placedFrames;

    /// <summary>Initializes a new instance of the <see cref="WasapiMixerOutput"/> class.</summary>
    /// <remarks>A failure after the first cycle is recorded in the render's audio recorder (the run's first audio failure).</remarks>
    internal WasapiMixerOutput()
    {
    }

    /// <summary>How far the output's thread got in its first open, in order; <see cref="StartTrace"/> reports the last reached.</summary>
    private enum StartStep
    {
        /// <summary>The thread has not run yet.</summary>
        NotBegun,

        /// <summary>Joining the multithreaded COM apartment.</summary>
        JoiningApartment,

        /// <summary>Registering for default render endpoint changes.</summary>
        WatchingDefault,

        /// <summary>Opening the stream on the default render endpoint.</summary>
        Opening,

        /// <summary>The first stream opened.</summary>
        Opened,
    }

    /// <inheritdoc />
    public long AcceptedFrames => Interlocked.Read(ref _acceptedFrames);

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
        Interlocked.Exchange(ref _acceptedFrames, 0);
        _endpointFailureReported = false;
        _signals.DefaultChanged = false;
        _ = _signals.Wake.Reset();
        _trace.Begin();
        _thread = new Thread(Run) { IsBackground = true, Name = "DENICE browser audio output", Priority = ThreadPriority.Highest };
        _thread.Start(render);
        try
        {
            MixerOutputStart.WaitForFirstCycle(StartedCycles, ServiceLookup.Get<TimeProvider>(), () => _trace.Describe(Reopened));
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

    /// <summary>
    /// Gets a cycle's first frame on the stream's own sequence, which places the warm-up's lead and cue and decides when the
    /// mixer places a cycle again; its host stamp (<see cref="OutputNanoseconds"/>) still stamps what the mixer records. The
    /// frames written since the stream last ran dry play one after another, whatever the stamp says: the stamp is the clock
    /// at the thread's wake plus the padding the audio engine reports, and moves by a cycle or more between fills when the
    /// device played every frame in order. A cycle written when nothing was queued (the device may have played silence)
    /// starts the sequence again at its host stamp, as does the first cycle of a stream.
    /// </summary>
    /// <param name="outputNanoseconds">The cycle's host stamp.</param>
    /// <param name="queuedFrames">The frames the device will play before this cycle.</param>
    /// <param name="frames">The cycle's frames.</param>
    /// <returns>The cycle's first frame on the stream's sequence, in host nanoseconds.</returns>
    internal long Placement(long outputNanoseconds, uint queuedFrames, int frames)
    {
        if (queuedFrames == 0 || _placementOrigin == long.MinValue)
        {
            _placementOrigin = outputNanoseconds;
            _placedFrames = 0;
        }

        long placement = _placementOrigin + FrameClock.Nanoseconds(_placedFrames, IMixer.SampleRate);
        _placedFrames += frames;
        return placement;
    }

    // Report to the renderer that opened this output. The mixer also counts failures for startup.
    private static bool RecordFailure(IMixerRender render, Exception error) =>
        render is IMixer mixer
            ? mixer.RecordFailure(CallbackSites.MixerRender, error)
            : render.Failures.Record(CallbackSites.MixerRender, error);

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
            // Each step is recorded before its call, so a start that times out names the call it was still in.
            _trace.Enter(StartStep.JoiningApartment);
            bool opened = ServiceLookup.Get<IComApartment>().TryJoinMultithreaded(out apartment, out ComFailure failure);
            if (opened)
            {
                _trace.Enter(StartStep.WatchingDefault);
                opened = endpoint.TryWatchDefault(_signals.EndpointChanged, out watch, out failure);
            }

            if (opened)
            {
                _trace.Enter(StartStep.Opening);
                opened = endpoint.TryOpen(IMixer.SampleRate, _signals.Wake, out stream, out failure);
            }

            if (!opened)
            {
                throw new AudioDeviceException(failure.Describe());
            }

            _trace.Enter(StartStep.Opened);
            RenderUntilStopped(render, endpoint, ref stream);
        }
        catch (Exception error) when (RecordFailure(render, error))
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

            if (!signalled)
            {
                continue;
            }

            _trace.Woke();
            if (FillCycle(render, stream) is { } failure)
            {
                // AUDCLNT_E_DEVICE_INVALIDATED and every other stream failure: reopen on the current default endpoint.
                ReportEndpointFailure(render, failure, string.Create(CultureInfo.InvariantCulture, $"the stream failed with 0x{failure.Status:x8}"));
                stream.Dispose();
                stream = Reopen(render, endpoint);
            }
        }
    }

    private IRenderOutput? Reopen(IMixerRender render, IRenderEndpoint endpoint)
    {
        _trace.ReopenAttempted();
        if (endpoint.TryOpen(IMixer.SampleRate, _signals.Wake, out IRenderOutput? reopened, out ComFailure failure))
        {
            Interlocked.Increment(ref _reopened);
            _placementOrigin = long.MinValue;
            return reopened;
        }

        ReportEndpointFailure(render, failure, failure.Describe());
        return null;
    }

    // Only the first stream failure of each outage is reported to the render: the next write the stream takes ends it.
    private void ReportEndpointFailure(IMixerRender render, ComFailure failure, string reason)
    {
        _trace.Failed(failure);
        if (!_endpointFailureReported)
        {
            _endpointFailureReported = true;
            _ = RecordFailure(render, new AudioDeviceException("The Windows audio output lost its render endpoint (" + reason + "); it keeps reopening the default endpoint."));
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
            _trace.FoundFull();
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
            long host = OutputNanoseconds(clock.GetTimestamp(), clock.TimestampFrequency, queued);
            long placement = Placement(host, queued, count);
            if (render is IMixer mixer)
            {
                mixer.RenderCycle(_left.AsSpan(offset, count), _right.AsSpan(offset, count), host, host, host, placement);
            }
            else
            {
                render.RenderCycle(_left.AsSpan(offset, count), _right.AsSpan(offset, count), host);
            }

            queued += (uint)count;
            Interlocked.Increment(ref _cycles);
        }

        if (!stream.TryWrite(_left.AsSpan(0, frames), _right.AsSpan(0, frames), out failure))
        {
            return failure;
        }

        // The endpoint took the frames: the output's accepted result, and the end of any outage, so the next failure is
        // reported again.
        _ = Interlocked.Add(ref _acceptedFrames, frames);
        _endpointFailureReported = false;
        return null;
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

    /// <summary>
    /// The output's own account of a start, written on its thread and read by <see cref="Open"/> when the first-cycle wait
    /// gives up: when the first open began, the step it reached and how long it took, the wakes and full-buffer polls since
    /// the stream opened, the reopen attempts and the last stream failure (its call and HRESULT). Times are on the lookup's
    /// clock, counted from the moment <see cref="Open"/> started the thread and its wait.
    /// </summary>
    private sealed class StartTrace
    {
        private long _started;
        private long _began;
        private long _opened;
        private int _step;
        private long _wakes;
        private long _fullPolls;
        private long _reopenAttempts;
        private string? _lastFailure;

        /// <summary>Starts a new account: called by <see cref="Open"/> just before it starts the thread and waits.</summary>
        internal void Begin()
        {
            _started = ServiceLookup.Get<TimeProvider>().GetTimestamp();
            _began = 0;
            _opened = 0;
            Volatile.Write(ref _step, (int)StartStep.NotBegun);
            Interlocked.Exchange(ref _wakes, 0);
            Interlocked.Exchange(ref _fullPolls, 0);
            Interlocked.Exchange(ref _reopenAttempts, 0);
            Volatile.Write(ref _lastFailure, null);
        }

        /// <summary>Records that the thread reached a step of its first open; the first step also marks when opening began.</summary>
        /// <param name="step">The step.</param>
        internal void Enter(StartStep step)
        {
            long now = ServiceLookup.Get<TimeProvider>().GetTimestamp();
            if (step == StartStep.JoiningApartment)
            {
                Volatile.Write(ref _began, now);
            }
            else if (step == StartStep.Opened)
            {
                Volatile.Write(ref _opened, now);
            }

            Volatile.Write(ref _step, (int)step);
        }

        /// <summary>Records a wake from the stream.</summary>
        internal void Woke() => Interlocked.Increment(ref _wakes);

        /// <summary>Records a wake that found the device buffer full, so nothing was rendered.</summary>
        internal void FoundFull() => Interlocked.Increment(ref _fullPolls);

        /// <summary>Records an attempt to reopen the stream.</summary>
        internal void ReopenAttempted() => Interlocked.Increment(ref _reopenAttempts);

        /// <summary>Records a stream failure as the last one.</summary>
        /// <param name="failure">The failure.</param>
        internal void Failed(ComFailure failure) => Volatile.Write(ref _lastFailure, failure.Describe());

        /// <summary>Describes the start so far, as the end of the timeout's message.</summary>
        /// <param name="reopened">The reopen attempts that opened a stream.</param>
        /// <returns>The account: a sentence ending with a period.</returns>
        internal string Describe(long reopened)
        {
            var step = (StartStep)Volatile.Read(ref _step);
            long now = ServiceLookup.Get<TimeProvider>().GetTimestamp();
            long began = Volatile.Read(ref _began);
            string progress = step switch
            {
                StartStep.NotBegun => string.Create(CultureInfo.InvariantCulture, $"the stream had not opened: the output's thread had not begun {Milliseconds(_started, now)} ms into the wait"),
                StartStep.Opened => string.Create(CultureInfo.InvariantCulture, $"the stream opened: opening began {Milliseconds(_started, began)} ms into the wait and took {Milliseconds(began, Volatile.Read(ref _opened))} ms; wakes from the stream since: {Interlocked.Read(ref _wakes)} ({Interlocked.Read(ref _fullPolls)} with the device buffer full)"),
                _ => string.Create(CultureInfo.InvariantCulture, $"the stream had not opened: opening began {Milliseconds(_started, began)} ms into the wait and was still {Doing(step)} {Milliseconds(began, now)} ms later"),
            };
            string failure = Volatile.Read(ref _lastFailure) is { } last ? "last stream failure: " + last : "no stream failure recorded.";
            return string.Create(CultureInfo.InvariantCulture, $"{progress}; reopen attempts: {Interlocked.Read(ref _reopenAttempts)} ({reopened} opened); {failure}");
        }

        private static string Doing(StartStep step) => step switch
        {
            StartStep.JoiningApartment => "joining the multithreaded COM apartment",
            StartStep.WatchingDefault => "registering for default render endpoint changes",
            _ => "opening the stream on the default render endpoint",
        };

        private static string Milliseconds(long from, long to) => ServiceLookup.Get<TimeProvider>().GetElapsedTime(from, to).TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture);
    }
}
