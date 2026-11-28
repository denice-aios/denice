// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// Redirection proof build only (DeniceAudioRedirectionProof): the client's accounting and the last answers given to
/// Chromium's IAudioClock.GetPosition (the final-tail clock question), written to the proof log at Stop and Reset. No
/// behaviour depends on them. Normal builds do not compile this file.
/// </summary>
internal sealed partial class WasapiRedirectedClient
{
    private const int PositionHistory = 64;
    private readonly PositionAnswer[] _positions = new PositionAnswer[PositionHistory];
    private long _positionCalls;
    private long _released;
    private long _releasedSounding;

    partial void NoteStopped()
    {
        RedirectionDiagnostics.Note($"IAudioClient.Stop on {_device} at {HostMilliseconds():F1} ms: {Accounting()}, underruns {_ring.Underruns}");
        long calls = Interlocked.Read(ref _positionCalls);
        long first = Math.Max(0, calls - PositionHistory);
        var lines = new StringBuilder();
        for (long call = first; call < calls; call++)
        {
            PositionAnswer answer = _positions[call % PositionHistory];
            _ = lines.Append(CultureInfo.InvariantCulture, $"\n  GetPosition #{call} at {answer.HostMilliseconds:F1} ms: position {answer.Position}, counter {answer.CounterMilliseconds:F1} ms, written {answer.Written}, queued {answer.Queued}");
        }

        RedirectionDiagnostics.Note($"IAudioClient.GetPosition history on {_device} ({calls} calls, last {calls - first}):{lines}");
    }

    partial void NoteReset() =>
        RedirectionDiagnostics.Note($"IAudioClient.Reset on {_device} at {HostMilliseconds():F1} ms: discarded {_ring.Pending} queued frames ({_ring.PendingSounding} sounding); {Accounting()}");

    partial void NoteReleased(float[] left, float[] right)
    {
        long sounding = 0;
        for (int frame = 0; frame < left.Length; frame++)
        {
            sounding += left[frame] != 0 || right[frame] != 0 ? 1 : 0;
        }

        Interlocked.Add(ref _released, left.Length);
        Interlocked.Add(ref _releasedSounding, sounding);
    }

    partial void NotePosition(long position, long counter)
    {
        long call = Interlocked.Increment(ref _positionCalls) - 1;
        _positions[call % PositionHistory] = new PositionAnswer(HostMilliseconds(), position, counter / 10_000.0, _ring.Written, _ring.Pending);
    }

    /// <summary>Released, mixed and queued frames of this stream, each with its sounding count.</summary>
    private string Accounting() =>
        $"released {Interlocked.Read(ref _released)} ({Interlocked.Read(ref _releasedSounding)} sounding), mixed {_ring.Mixed} ({_ring.MixedSounding} sounding), queued {_ring.Pending} ({_ring.PendingSounding} sounding)";

    private double HostMilliseconds() => _clock.GetTimestamp() * 1000.0 / _clock.TimestampFrequency;

    /// <summary>One GetPosition answer, for the diagnostic history.</summary>
    /// <param name="HostMilliseconds">When Chromium asked, on the host clock.</param>
    /// <param name="Position">The position returned (frames mixed since the last Reset).</param>
    /// <param name="CounterMilliseconds">The QPC counter returned, in milliseconds.</param>
    /// <param name="Written">Frames Chromium had released by then.</param>
    /// <param name="Queued">Frames released but not yet mixed by then.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PositionAnswer(double HostMilliseconds, long Position, double CounterMilliseconds, long Written, long Queued);
}
