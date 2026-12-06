// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// THROWAWAY (probe/capture-origin, never merged): timestamped lines of Denice's frame requests, paints, close, drain and
/// CEF shutdown, written to DENICE_PROBE_LOG. The time is the monotonic clock in microseconds (mach time on macOS), the
/// clock Chromium's trace uses.
/// </summary>
internal sealed class CaptureProbeLog
{
    private readonly ConcurrentQueue<string> _lines = new();

    /// <summary>Records one event, when the probe is on.</summary>
    /// <param name="what">The event.</param>
    internal static void Add(string what) => ServiceLookup.Get<CaptureProbeLog>().Record(what);

    /// <summary>Writes every line so far to the probe's file.</summary>
    internal static void Flush() => ServiceLookup.Get<CaptureProbeLog>().Write();

    private static string? Path() =>
        ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_PROBE_LOG") is { Length: > 0 } path ? path : null;

    private void Record(string what)
    {
        if (Path() is not null)
        {
            _lines.Enqueue(string.Create(CultureInfo.InvariantCulture, $"{(long)(ServiceLookup.Get<TimeProvider>().GetTimestamp() * (1e6 / ServiceLookup.Get<TimeProvider>().TimestampFrequency))} {what}"));
        }
    }

    private void Write()
    {
        if (Path() is { } path)
        {
            ServiceLookup.Get<IFileWriter>().WriteAllText(path, string.Join('\n', _lines) + "\n");
        }
    }
}
