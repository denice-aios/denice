// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A test-only mixer output with no device that behaves like one: a background loop renders one 5 ms cycle (240 frames at
/// 48 kHz) per period of the injected clock, stamped with the cycle's output time and sample time (the start plus one
/// period, and one cycle of frames, per slot), so the mixer core runs at real-time pace on any OS, including hosts with no
/// audio endpoint. Like a Core Audio device it never renders cycles back to back to catch up: a wake later than the next
/// cycle's slot renders the slot due now, and the slots it missed are skipped, counted (<see cref="SkippedCycles"/>,
/// <see cref="LateWakes"/>) and visible to the mixer as the jump in host and sample time. A fixture on the system clock asks
/// for real-time pacing: like a device's I/O thread the loop then runs on its own highest-priority thread and waits for each
/// slot by spinning on the clock, because a timer wake through the thread pool came up to 50 ms late beside CEF in CI (run
/// 46516479610: 331 of 497 wakes late, 945 cycles skipped). Unit tests on a fake clock keep the clock's own waits.
/// Nothing reaches any device. A recording output also keeps every cycle's host time and its left channel (empty when
/// silent), the drained mix a fixture reads back (<see cref="Recorded"/>). An OS whose mixer renders through its own
/// device structures (the macOS Core Audio cycle) supplies the <see cref="CycleRenderer"/> that fills one cycle.
/// </summary>
internal sealed class FakeMixerOutput : IMixerOutput
{
    /// <summary>The frames rendered per cycle.</summary>
    internal const int CycleFrames = 240;

    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(5);
    private static readonly CycleRenderer RenderDirectly = (render, left, right, hostNanoseconds, _) => render.RenderCycle(left, right, hostNanoseconds);
    private readonly float[] _left = new float[CycleFrames];
    private readonly float[] _right = new float[CycleFrames];
    private readonly bool _record;
    private readonly bool _realTime;
    private readonly CycleRenderer _renderCycle;
    private readonly Lock _recording = new();
    private readonly List<float[]> _packets = [];
    private readonly List<long> _packetTimes = [];
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private Thread? _thread;
    private long _cycles;
    private long _wakes;
    private long _lateWakes;
    private long _skippedCycles;
    private long _longestLateTicks;
    private long _audibleCycles;

    /// <summary>Initializes a new instance of the <see cref="FakeMixerOutput"/> class.</summary>
    /// <param name="record">Whether to keep every cycle's host time and left channel.</param>
    /// <param name="renderCycle">Fills one cycle; by default the mixer's own <see cref="IMixerRender.RenderCycle"/>.</param>
    /// <param name="realTime">Whether to pace like a device's I/O thread, on the system clock: its own thread, spinning to each slot.</param>
    internal FakeMixerOutput(bool record = false, CycleRenderer? renderCycle = null, bool realTime = false)
    {
        _record = record;
        _realTime = realTime;
        _renderCycle = renderCycle ?? RenderDirectly;
    }

    /// <summary>Fills one cycle of the mixer into the output's channels, as the OS's device callback would.</summary>
    /// <param name="render">The mixer.</param>
    /// <param name="left">The left channel to fill.</param>
    /// <param name="right">The right channel to fill.</param>
    /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
    /// <param name="sampleTime">The cycle's first frame on the device's sample timeline, which a skipped cycle leaves a gap in.</param>
    internal delegate void CycleRenderer(IMixerRender render, float[] left, float[] right, long hostNanoseconds, long sampleTime);

    /// <summary>Gets the cycles rendered so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <summary>Gets the times the loop woke from its wait (each wake renders one cycle).</summary>
    internal long Wakes => Interlocked.Read(ref _wakes);

    /// <summary>Gets the wakes that came after the next cycle's slot had passed.</summary>
    internal long LateWakes => Interlocked.Read(ref _lateWakes);

    /// <summary>Gets the cycles skipped because their slot passed while the loop slept, as a device's overload drops them.</summary>
    internal long SkippedCycles => Interlocked.Read(ref _skippedCycles);

    /// <summary>Gets the longest time a wake came after the slot it was due for.</summary>
    internal TimeSpan LongestLate => TimeSpan.FromTicks(Interlocked.Read(ref _longestLateTicks));

    /// <summary>Gets the cycles whose mix, what a device would play, held a sample above silence.</summary>
    internal long AudibleCycles => Interlocked.Read(ref _audibleCycles);

    /// <inheritdoc />
    public void Start(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_stop is not null)
        {
            throw new InvalidOperationException("The fake mixer output has already started.");
        }

        _stop = new CancellationTokenSource();
        CancellationToken token = _stop.Token;
        if (_realTime)
        {
            _thread = new Thread(() => Run(render, clock, token)) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Fake mixer output" };
            _thread.Start();
        }
        else
        {
            _loop = Task.Run(() => Run(render, clock, token), token);
        }

        MixerOutputStart.WaitForFirstCycle(() => Cycles, clock);
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (_stop is null)
        {
            return;
        }

        _stop.Cancel();
        _loop?.GetAwaiter().GetResult();
        _thread?.Join();
        _loop = null;
        _thread = null;
        _stop.Dispose();
        _stop = null;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <summary>Gets a copy of what a recording output kept: each cycle's left channel (empty when silent) and host milliseconds.</summary>
    /// <returns>The packets and their times, in render order.</returns>
    internal RecordedMix Recorded()
    {
        lock (_recording)
        {
            return new RecordedMix([.. _packets], [.. _packetTimes]);
        }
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
        long originNanoseconds = (long)(origin * (1_000_000_000.0 / clock.TimestampFrequency));
        long cycle = 0;
        while (!stop.IsCancellationRequested)
        {
            long nanoseconds = originNanoseconds + (cycle * Period.Ticks * 100);
            _renderCycle(render, _left, _right, nanoseconds, cycle * CycleFrames);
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
                }
            }

            _ = Interlocked.Increment(ref _cycles);
            long next = cycle + 1;
            if (!WaitForSlot(Period * next, clock, origin, stop))
            {
                return;
            }

            _ = Interlocked.Increment(ref _wakes);
            cycle = NextCycle(next, clock.GetElapsedTime(origin));
        }
    }

    /// <summary>Waits until a slot's time; false when the output stopped meanwhile.</summary>
    private bool WaitForSlot(TimeSpan slot, TimeProvider clock, long origin, CancellationToken stop)
    {
        if (_realTime)
        {
            // A device's I/O thread runs at its slot; spinning on the clock keeps this one there, as a timer wake does not.
            var spin = default(SpinWait);
            while (clock.GetElapsedTime(origin) < slot)
            {
                if (stop.IsCancellationRequested)
                {
                    return false;
                }

                spin.SpinOnce(sleep1Threshold: -1);
            }

            return !stop.IsCancellationRequested;
        }

        TimeSpan wait = slot - clock.GetElapsedTime(origin);
        if (wait <= TimeSpan.Zero)
        {
            return !stop.IsCancellationRequested;
        }

        try
        {
            Task.Delay(wait, clock, stop).GetAwaiter().GetResult();
            return true;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gets the cycle to render after a wake: the next one, or, when its slot has already passed, the slot due now, skipping
    /// the missed ones as a device does rather than rendering them back to back.
    /// </summary>
    private long NextCycle(long next, TimeSpan elapsed)
    {
        long due = elapsed.Ticks / Period.Ticks;
        if (due <= next)
        {
            return next;
        }

        _ = Interlocked.Increment(ref _lateWakes);
        _ = Interlocked.Add(ref _skippedCycles, due - next);
        long late = (elapsed - (Period * next)).Ticks;
        if (late > Interlocked.Read(ref _longestLateTicks))
        {
            _ = Interlocked.Exchange(ref _longestLateTicks, late);
        }

        return due;
    }

    /// <summary>What a recording output kept.</summary>
    /// <param name="Packets">Each cycle's left channel, empty when silent.</param>
    /// <param name="Times">Each cycle's host time in milliseconds.</param>
    internal sealed record RecordedMix(IReadOnlyList<float[]> Packets, IReadOnlyList<long> Times);
}
