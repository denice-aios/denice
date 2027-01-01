// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A test-only mixer output with no device that behaves like one: a background loop renders one cycle of its I/O buffer
/// (by default 240 frames, 5 ms at 48 kHz) per buffer period of the injected clock, stamped with the cycle's output time and
/// sample time (the start plus one buffer period, and one buffer of frames, per slot), so the mixer core runs at real-time
/// pace on any OS, including hosts with no audio endpoint. A wake later than a whole buffer past the next cycle's slot is
/// counted (<see cref="LateWakes"/>, <see cref="LongestLate"/>) and handled as the modelled device handles it
/// (<see cref="MissedSlots"/>): like a Core Audio device by default, it never renders cycles back to back to catch up; it
/// renders the slot due now, and the slots it missed are skipped, counted (<see cref="SkippedCycles"/>) and visible to the
/// mixer as the jump in host and sample time. Like a PulseAudio playback stream, which asks for every frame of its timeline
/// and absorbs a late request in its server-side buffer, it renders the missed slots back to back instead.
/// Nothing reaches any device. A recording output also keeps every cycle's host time and its left channel (empty when
/// silent), the drained mix a fixture reads back (<see cref="Recorded"/>). An OS whose mixer renders through its own
/// device structures (the macOS Core Audio cycle) supplies the <see cref="CycleRenderer"/> that fills one cycle.
/// </summary>
internal sealed class FakeMixerOutput : IMixerOutput
{
    /// <summary>The frames rendered per cycle unless the output is given its device's I/O buffer size.</summary>
    internal const int CycleFrames = 240;

    private static readonly CycleRenderer RenderDirectly = (render, left, right, hostNanoseconds, _) => render.RenderCycle(left, right, hostNanoseconds);
    private readonly float[] _left;
    private readonly float[] _right;
    private readonly int _bufferFrames;
    private readonly bool _record;
    private readonly CycleRenderer _renderCycle;
    private readonly Action<long, long, long, long>? _observeWake;
    private readonly TimeSpan _bufferedTime;
    private readonly Lock _recording = new();
    private readonly List<float[]> _packets = [];
    private readonly List<long> _packetTimes = [];
    private readonly List<double> _renderedTimes = [];
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private long _cycles;
    private long _wakes;
    private long _lateWakes;
    private long _skippedCycles;
    private long _longestLateTicks;
    private long _audibleCycles;

    /// <summary>Initializes a new instance of the <see cref="FakeMixerOutput"/> class.</summary>
    /// <param name="record">Whether to keep every cycle's host time and left channel.</param>
    /// <param name="renderCycle">Fills one cycle; by default the mixer's own <see cref="IMixerRender.RenderCycle"/>.</param>
    /// <param name="bufferFrames">The I/O buffer the output models: the frames of one cycle, rendered once per their duration.</param>
    /// <param name="observeWake">Optional wait-start ticks, wake ticks, next slot and chosen slot.</param>
    /// <param name="missedSlots">What a late wake does with the slots that passed while the loop slept.</param>
    /// <param name="bufferedTime">How late the output may wake before it skips missed slots. Render without a limit models a continuous server timeline.</param>
    internal FakeMixerOutput(bool record = false, CycleRenderer? renderCycle = null, int bufferFrames = CycleFrames, Action<long, long, long, long>? observeWake = null, MissedSlots missedSlots = MissedSlots.Skip, TimeSpan? bufferedTime = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferFrames);
        _bufferFrames = bufferFrames;
        _left = new float[bufferFrames];
        _right = new float[bufferFrames];
        _record = record;
        _renderCycle = renderCycle ?? RenderDirectly;
        _observeWake = observeWake;
        _bufferedTime = bufferedTime ?? (missedSlots == MissedSlots.Render ? TimeSpan.MaxValue : TimeSpan.Zero);
    }

    /// <summary>Fills one cycle of the mixer into the output's channels, as the OS's device callback would.</summary>
    /// <param name="render">The mixer.</param>
    /// <param name="left">The left channel to fill.</param>
    /// <param name="right">The right channel to fill.</param>
    /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
    /// <param name="sampleTime">The cycle's first frame on the device's sample timeline, which a skipped cycle leaves a gap in.</param>
    internal delegate void CycleRenderer(IMixerRender render, float[] left, float[] right, long hostNanoseconds, long sampleTime);

    /// <summary>What a late wake does with the slots that passed while the output's loop slept: the device it models.</summary>
    internal enum MissedSlots
    {
        /// <summary>Skip them and render the slot due now, as a Core Audio device drops the cycles an overload misses.</summary>
        Skip,

        /// <summary>
        /// Render them back to back, each at its own slot, as a PulseAudio playback stream requests every frame of its
        /// timeline: a late client request is played from the server's buffer and the next request asks for the frames
        /// that followed, never a jump.
        /// </summary>
        Render,
    }

    /// <inheritdoc />
    /// <remarks>The modelled device takes every cycle the output renders.</remarks>
    public long AcceptedFrames => Interlocked.Read(ref _cycles) * _bufferFrames;

    /// <summary>Gets the time one cycle covers, one buffer at 48 kHz: the loop renders a cycle each period on the injected clock.</summary>
    internal TimeSpan Period => Slot(1);

    /// <summary>Gets a value indicating whether the output is started and not yet stopped.</summary>
    internal bool IsStarted => _loop is not null;

    /// <summary>Gets the cycles rendered so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <summary>Gets the times the loop woke from its wait (each wake renders one cycle).</summary>
    internal long Wakes => Interlocked.Read(ref _wakes);

    /// <summary>Gets the wakes that came a whole buffer or more after the next cycle's slot, whatever was done with the missed slots.</summary>
    internal long LateWakes => Interlocked.Read(ref _lateWakes);

    /// <summary>Gets the cycles skipped because their slot passed while the loop slept, as a device's overload drops them.</summary>
    internal long SkippedCycles => Interlocked.Read(ref _skippedCycles);

    /// <summary>Gets the longest time a wake came after the slot it was due for.</summary>
    internal TimeSpan LongestLate => TimeSpan.FromTicks(Interlocked.Read(ref _longestLateTicks));

    /// <summary>Gets the cycles whose mix, what a device would play, held a sample above silence.</summary>
    internal long AudibleCycles => Interlocked.Read(ref _audibleCycles);

    /// <inheritdoc />
    public void Open(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_loop is not null)
        {
            throw new InvalidOperationException("The fake mixer output has already started.");
        }

        _stop = new CancellationTokenSource();
        CancellationToken token = _stop.Token;
        _loop = DedicatedThread.Run(() => Run(render, clock, token));
        MixerOutputStart.WaitForFirstCycle(() => Cycles, clock);
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_loop is null || _stop is null)
        {
            return;
        }

        _stop.Cancel();
        _loop.GetAwaiter().GetResult();
        _loop = null;
        _stop.Dispose();
        _stop = null;
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <summary>Gets a copy of what a recording output kept: each cycle's left channel (empty when silent) and host milliseconds.</summary>
    /// <returns>The packets and their times, in render order.</returns>
    internal RecordedMix Recorded()
    {
        lock (_recording)
        {
            return new RecordedMix([.. _packets], [.. _packetTimes], [.. _renderedTimes]);
        }
    }

    /// <summary>
    /// Gets the cycle to render after a wake: the next one, or, when its slot has already passed and the output skips missed
    /// slots, the slot due now. An output that renders missed slots renders the next one at once and the loop's next waits are
    /// already over, so it renders the missed slots back to back until it is back on its schedule.
    /// </summary>
    /// <param name="next">First cycle still to render.</param>
    /// <param name="elapsed">Time since the output started.</param>
    /// <returns>The next cycle while buffered, otherwise the cycle due now.</returns>
    internal long NextCycle(long next, TimeSpan elapsed)
    {
        long due = elapsed.Ticks * MixerCore.SampleRate / (_bufferFrames * TimeSpan.TicksPerSecond);
        if (due <= next)
        {
            return next;
        }

        _ = Interlocked.Increment(ref _lateWakes);
        long late = (elapsed - Slot(next)).Ticks;
        if (late > Interlocked.Read(ref _longestLateTicks))
        {
            _ = Interlocked.Exchange(ref _longestLateTicks, late);
        }

        if (late <= _bufferedTime.Ticks)
        {
            return next;
        }

        _ = Interlocked.Add(ref _skippedCycles, due - next);
        return due;
    }

    private static bool IsAudible(float[] samples)
    {
        foreach (float sample in samples)
        {
            if (Math.Abs(sample) > 1e-4f)
            {
                return true;
            }
        }

        return false;
    }

    private void Run(IMixerRender render, TimeProvider clock, CancellationToken stop)
    {
        long origin = clock.GetTimestamp();
        long originNanoseconds = FrameClock.Nanoseconds(origin, clock.TimestampFrequency);
        long cycle = 0;
        while (!stop.IsCancellationRequested)
        {
            long nanoseconds = originNanoseconds + (cycle * _bufferFrames * 1_000_000_000L / MixerCore.SampleRate);
            _renderCycle(render, _left, _right, nanoseconds, cycle * _bufferFrames);
            double rendered = clock.GetTimestamp() * (1000.0 / clock.TimestampFrequency);
            bool audible = IsAudible(_left) || IsAudible(_right);
            if (audible)
            {
                _ = Interlocked.Increment(ref _audibleCycles);
            }

            if (_record)
            {
                lock (_recording)
                {
                    _packets.Add(_left.Any(sample => sample != 0f) ? [.. _left] : []);
                    _packetTimes.Add(nanoseconds / 1_000_000);
                    _renderedTimes.Add(rendered);
                }
            }

            _ = Interlocked.Increment(ref _cycles);
            long next = cycle + 1;
            long waitStarted = _observeWake is null ? 0 : clock.GetTimestamp();
            if (!WaitForSlot(clock, origin, next, stop))
            {
                return;
            }

            _ = Interlocked.Increment(ref _wakes);
            long woke = clock.GetTimestamp();
            cycle = NextCycle(next, clock.GetElapsedTime(origin, woke));
            _observeWake?.Invoke(waitStarted, woke, next, cycle);
        }
    }

    private bool WaitForSlot(TimeProvider clock, long origin, long next, CancellationToken stop)
    {
        TimeSpan deadline = Slot(next);
        TimeSpan wait = deadline - clock.GetElapsedTime(origin);
        if (_bufferedTime > TimeSpan.Zero && _bufferedTime < TimeSpan.MaxValue)
        {
            // The Windows screen fixture models an event-driven output. A timer completing on the pool
            // can wake the dedicated thread later than the whole buffer. Pace it on the injected clock
            // instead. NextCycle still charges every late wake against the same buffer duration.
            while (clock.GetElapsedTime(origin) < deadline)
            {
                if (stop.IsCancellationRequested)
                {
                    return false;
                }

                Thread.Yield();
            }
        }
        else if (wait > TimeSpan.Zero)
        {
            try
            {
                Task.Delay(wait, clock, stop).GetAwaiter().GetResult();
            }
            catch (TaskCanceledException)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Gets a cycle's slot: its time from the start, one buffer period per cycle.</summary>
    private TimeSpan Slot(long cycle) => TimeSpan.FromTicks(cycle * _bufferFrames * TimeSpan.TicksPerSecond / MixerCore.SampleRate);

    /// <summary>What a recording output kept.</summary>
    /// <param name="Packets">Each cycle's left channel, empty when silent.</param>
    /// <param name="Times">Each cycle's host time in milliseconds: its slot, when its samples are output.</param>
    /// <param name="RenderedTimes">
    /// The host milliseconds at which each cycle's render finished. A cycle is rendered after its slot, as late as the
    /// output's wake, so it can carry samples queued after its slot time but never samples queued after this time.
    /// </param>
    internal sealed record RecordedMix(IReadOnlyList<float[]> Packets, IReadOnlyList<long> Times, IReadOnlyList<double> RenderedTimes);
}
