// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Denice.Composition;
using Denice.CrossPlatform.Audio;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>
/// One redirected client's accounting and the last answers it gave Chromium's IAudioClock.GetPosition (the final-tail clock
/// question), written to the proof log at Stop and Reset. No behaviour depends on them. The proof's probe
/// (<see cref="WindowsRedirectionProof"/>) keeps one per client queue.
/// </summary>
/// <param name="device">The endpoint id the client was activated on.</param>
/// <param name="ring">The client's queue.</param>
internal sealed class ClientHistory(string device, RedirectedRing ring)
{
    private const int PositionHistory = 64;
    private readonly PositionAnswer[] _positions = new PositionAnswer[PositionHistory];
    private long _positionCalls;
    private long _released;
    private long _releasedSounding;

    /// <summary>Chromium stopped the client: writes its accounting and GetPosition history to the proof log.</summary>
    internal void Stopped()
    {
        ServiceLookup.Get<IAudioTrace>().Note($"IAudioClient.Stop on {device} at {HostNow():F1} ms: {Accounting()}, underruns {ring.Underruns}");
        long calls = Interlocked.Read(ref _positionCalls);
        long first = Math.Max(0, calls - PositionHistory);
        var lines = new StringBuilder();
        for (long call = first; call < calls; call++)
        {
            PositionAnswer answer = _positions[call % PositionHistory];
            _ = lines.Append(CultureInfo.InvariantCulture, $"\n  GetPosition #{call} at {answer.HostMilliseconds:F1} ms: position {answer.Position}, counter {answer.CounterMilliseconds:F1} ms, written {answer.Written}, queued {answer.Queued}");
        }

        ServiceLookup.Get<IAudioTrace>().Note($"IAudioClient.GetPosition history on {device} ({calls} calls, last {calls - first}):{lines}");
    }

    /// <summary>Chromium reset the client: writes what it discarded to the proof log.</summary>
    internal void Reset() =>
        ServiceLookup.Get<IAudioTrace>().Note($"IAudioClient.Reset on {device} at {HostNow():F1} ms: discarded {ring.Pending} queued frames ({ring.PendingSounding} sounding); {Accounting()}");

    /// <summary>Counts one buffer Chromium released, and its sounding frames.</summary>
    /// <param name="left">The left channel.</param>
    /// <param name="right">The right channel.</param>
    internal void Released(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        long sounding = 0;
        for (int frame = 0; frame < left.Length; frame++)
        {
            sounding += left[frame] != 0 || right[frame] != 0 ? 1 : 0;
        }

        Interlocked.Add(ref _released, left.Length);
        Interlocked.Add(ref _releasedSounding, sounding);
    }

    /// <summary>Keeps one IAudioClock::GetPosition answer.</summary>
    /// <param name="position">The position reported.</param>
    /// <param name="counter">The QPC counter reported, in 100 ns units.</param>
    internal void Position(long position, long counter)
    {
        long call = Interlocked.Increment(ref _positionCalls) - 1;
        _positions[call % PositionHistory] = new PositionAnswer(HostNow(), position, counter / 10_000.0, ring.Written, ring.Pending);
    }

    /// <summary>The host clock now, in milliseconds.</summary>
    private static double HostNow()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        return clock.GetTimestamp() * 1000.0 / clock.TimestampFrequency;
    }

    /// <summary>Released, mixed and queued frames of this stream, each with its sounding count.</summary>
    private string Accounting() =>
        $"released {Interlocked.Read(ref _released)} ({Interlocked.Read(ref _releasedSounding)} sounding), mixed {ring.Mixed} ({ring.MixedSounding} sounding), queued {ring.Pending} ({ring.PendingSounding} sounding)";

    /// <summary>One GetPosition answer, for the position history.</summary>
    /// <param name="HostMilliseconds">When Chromium asked, on the host clock.</param>
    /// <param name="Position">The position returned (frames mixed since the last Reset).</param>
    /// <param name="CounterMilliseconds">The QPC counter returned, in milliseconds.</param>
    /// <param name="Written">The frames Chromium had released by then.</param>
    /// <param name="Queued">The frames queued and not yet mixed.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PositionAnswer(double HostMilliseconds, long Position, double CounterMilliseconds, long Written, long Queued);
}
