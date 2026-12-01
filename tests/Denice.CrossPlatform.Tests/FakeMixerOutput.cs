// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A test-only mixer output with no device: a background loop renders one 5 ms cycle (240 frames at 48 kHz) on the
/// injected clock's schedule, stamped with its scheduled output time (the start plus one period per cycle, as a device stamps
/// each cycle, even when a late wake renders several back to back), so the mixer core runs at real-time pace on any OS,
/// including hosts with no audio endpoint.
/// Nothing reaches any device. A recording output also keeps every cycle's host time and its left channel (empty when
/// silent), the drained mix a fixture reads back (<see cref="Recorded"/>). An OS whose mixer renders through its own
/// device structures (the macOS Core Audio cycle) supplies the <see cref="CycleRenderer"/> that fills one cycle.
/// </summary>
internal sealed class FakeMixerOutput : IMixerOutput
{
    /// <summary>The frames rendered per cycle.</summary>
    internal const int CycleFrames = 240;

    /// <summary>The time one cycle covers: the loop renders a cycle each period on the injected clock.</summary>
    internal static readonly TimeSpan Period = TimeSpan.FromMilliseconds(5);

    private readonly float[] _left = new float[CycleFrames];
    private readonly float[] _right = new float[CycleFrames];
    private readonly bool _record;
    private readonly CycleRenderer _renderCycle;
    private readonly Lock _recording = new();
    private readonly List<float[]> _packets = [];
    private readonly List<long> _packetTimes = [];
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private long _cycles;
    private long _wakes;
    private long _largestBurst;
    private long _audibleCycles;

    /// <summary>Initializes a new instance of the <see cref="FakeMixerOutput"/> class.</summary>
    /// <param name="record">Whether to keep every cycle's host time and left channel.</param>
    /// <param name="renderCycle">Fills one cycle; by default the mixer's own <see cref="IMixerRender.RenderCycle"/>.</param>
    internal FakeMixerOutput(bool record = false, CycleRenderer? renderCycle = null)
    {
        _record = record;
        _renderCycle = renderCycle ?? RenderDirectly;
    }

    /// <summary>Fills one cycle of the mixer into the output's channels, as the OS's device callback would.</summary>
    /// <param name="render">The mixer.</param>
    /// <param name="left">The left channel to fill.</param>
    /// <param name="right">The right channel to fill.</param>
    /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
    internal delegate void CycleRenderer(IMixerRender render, float[] left, float[] right, long hostNanoseconds);

    /// <summary>Gets the cycles rendered so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <summary>Gets the times the loop woke from its wait (each wake renders one or more cycles).</summary>
    internal long Wakes => Interlocked.Read(ref _wakes);

    /// <summary>Gets the cycles whose mix, what a device would play, held a sample above silence.</summary>
    internal long AudibleCycles => Interlocked.Read(ref _audibleCycles);

    /// <summary>Gets the most cycles rendered back to back after one wake, which shows the clock's wake granularity.</summary>
    internal long LargestBurst => Interlocked.Read(ref _largestBurst);

    /// <inheritdoc />
    public void Start(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_loop is not null)
        {
            throw new InvalidOperationException("The fake mixer output has already started.");
        }

        _stop = new CancellationTokenSource();
        CancellationToken token = _stop.Token;
        _loop = Task.Run(() => Run(render, clock, token), token);
        MixerOutputStart.WaitForFirstCycle(() => Cycles, clock);
    }

    /// <inheritdoc />
    public void Stop()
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

    private static void RenderDirectly(IMixerRender render, float[] left, float[] right, long hostNanoseconds) =>
        render.RenderCycle(left, right, hostNanoseconds);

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
        long burst = 0;
        while (!stop.IsCancellationRequested)
        {
            long nanoseconds = originNanoseconds + (cycle * Period.Ticks * 100);
            _renderCycle(render, _left, _right, nanoseconds);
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
            cycle++;
            burst++;
            TimeSpan wait = (Period * cycle) - clock.GetElapsedTime(origin);
            if (wait <= TimeSpan.Zero)
            {
                continue;
            }

            if (burst > Interlocked.Read(ref _largestBurst))
            {
                Interlocked.Exchange(ref _largestBurst, burst);
            }

            burst = 0;
            _ = Interlocked.Increment(ref _wakes);

            try
            {
                Task.Delay(wait, clock, stop).GetAwaiter().GetResult();
            }
            catch (TaskCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>What a recording output kept.</summary>
    /// <param name="Packets">Each cycle's left channel, empty when silent.</param>
    /// <param name="Times">Each cycle's host time in milliseconds.</param>
    internal sealed record RecordedMix(IReadOnlyList<float[]> Packets, IReadOnlyList<long> Times);
}
