// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Denice.CrossPlatform.Windows.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// One redirected client's accounting and the last answers it gave Chromium's IAudioClock.GetPosition (the final-tail clock
/// question), written to the proof log at Stop and Reset. No behaviour depends on them.
/// </summary>
/// <param name="device">The endpoint id the client was activated on.</param>
/// <param name="ring">The client's queue.</param>
/// <param name="clock">The injected clock.</param>
internal sealed class ClientHistory(string device, RedirectedRing ring, TimeProvider clock) : IRedirectedClientObserver
{
    private const int PositionHistory = 64;
    private readonly PositionAnswer[] _positions = new PositionAnswer[PositionHistory];
    private long _positionCalls;
    private long _released;
    private long _releasedSounding;

    /// <inheritdoc />
    public void Stopped()
    {
        AudioTrace.Note($"IAudioClient.Stop on {device} at {HostMilliseconds():F1} ms: {Accounting()}, underruns {ring.Underruns}");
        long calls = Interlocked.Read(ref _positionCalls);
        long first = Math.Max(0, calls - PositionHistory);
        var lines = new StringBuilder();
        for (long call = first; call < calls; call++)
        {
            PositionAnswer answer = _positions[call % PositionHistory];
            _ = lines.Append(CultureInfo.InvariantCulture, $"\n  GetPosition #{call} at {answer.HostMilliseconds:F1} ms: position {answer.Position}, counter {answer.CounterMilliseconds:F1} ms, written {answer.Written}, queued {answer.Queued}");
        }

        AudioTrace.Note($"IAudioClient.GetPosition history on {device} ({calls} calls, last {calls - first}):{lines}");
    }

    /// <inheritdoc />
    public void Reset() =>
        AudioTrace.Note($"IAudioClient.Reset on {device} at {HostMilliseconds():F1} ms: discarded {ring.Pending} queued frames ({ring.PendingSounding} sounding); {Accounting()}");

    /// <inheritdoc />
    public void Released(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        long sounding = 0;
        for (int frame = 0; frame < left.Length; frame++)
        {
            sounding += left[frame] != 0 || right[frame] != 0 ? 1 : 0;
        }

        Interlocked.Add(ref _released, left.Length);
        Interlocked.Add(ref _releasedSounding, sounding);
    }

    /// <inheritdoc />
    public void Position(long position, long counter)
    {
        long call = Interlocked.Increment(ref _positionCalls) - 1;
        _positions[call % PositionHistory] = new PositionAnswer(HostMilliseconds(), position, counter / 10_000.0, ring.Written, ring.Pending);
    }

    /// <summary>Released, mixed and queued frames of this stream, each with its sounding count.</summary>
    private string Accounting() =>
        $"released {Interlocked.Read(ref _released)} ({Interlocked.Read(ref _releasedSounding)} sounding), mixed {ring.Mixed} ({ring.MixedSounding} sounding), queued {ring.Pending} ({ring.PendingSounding} sounding)";

    private double HostMilliseconds() => clock.GetTimestamp() * 1000.0 / clock.TimestampFrequency;

    /// <summary>One GetPosition answer, for the diagnostic history.</summary>
    /// <param name="HostMilliseconds">When Chromium asked, on the host clock.</param>
    /// <param name="Position">The position returned (frames mixed since the last Reset).</param>
    /// <param name="CounterMilliseconds">The QPC counter returned, in milliseconds.</param>
    /// <param name="Written">The frames Chromium had released by then.</param>
    /// <param name="Queued">The frames queued and not yet mixed.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PositionAnswer(double HostMilliseconds, long Position, double CounterMilliseconds, long Written, long Queued);
}
