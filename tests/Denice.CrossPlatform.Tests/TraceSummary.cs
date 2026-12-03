// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Summarizes a Chromium trace read through the debugging port (Tracing.dataCollected events): where the browser's
/// threads spent their time, so a fixture log shows what held up the page's frames.
/// </summary>
internal static class TraceSummary
{
    private const double Microseconds = 1000;

    /// <summary>Gets the summary lines: the slices with the most total time, then the longest single slices.</summary>
    /// <param name="events">The protocol events the session read.</param>
    /// <param name="count">How many lines of each kind.</param>
    /// <returns>The lines.</returns>
    internal static IEnumerable<string> Lines(IEnumerable<JsonNode> events, int count)
    {
        JsonNode[] slices = [.. events
            .Where(message => string.Equals((string?)message["method"], "Tracing.dataCollected", StringComparison.Ordinal))
            .SelectMany(message => message["params"]?["value"]?.AsArray() ?? [])
            .OfType<JsonNode>()];
        Dictionary<string, string> threads = [];
        foreach (JsonNode slice in slices.Where(slice => string.Equals((string?)slice["ph"], "M", StringComparison.Ordinal) && string.Equals((string?)slice["name"], "thread_name", StringComparison.Ordinal)))
        {
            threads[Thread(slice)] = (string?)slice["args"]?["name"] ?? "?";
        }

        var complete = slices
            .Where(slice => string.Equals((string?)slice["ph"], "X", StringComparison.Ordinal) && slice["dur"] is not null)
            .Select(slice => new
            {
                Thread = threads.GetValueOrDefault(Thread(slice), Thread(slice)),
                Name = (string?)slice["name"] ?? "?",
                Start = (double)slice["ts"]!,
                Milliseconds = (double)slice["dur"]! / Microseconds,
            })
            .ToArray();
        if (complete.Length == 0)
        {
            yield return "trace: no complete slices (" + slices.Length.ToString(CultureInfo.InvariantCulture) + " events)";
            yield break;
        }

        double origin = complete.Min(slice => slice.Start);
        foreach (var group in complete.GroupBy(slice => (slice.Thread, slice.Name)).OrderByDescending(group => group.Sum(slice => slice.Milliseconds)).Take(count))
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"trace total: {group.Key.Thread} {group.Key.Name}: {group.Count()} slices, {group.Sum(slice => slice.Milliseconds):F0} ms, longest {group.Max(slice => slice.Milliseconds):F0} ms");
        }

        foreach (var slice in complete.OrderByDescending(slice => slice.Milliseconds).Take(count))
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"trace longest: at {(slice.Start - origin) / Microseconds:F0} ms {slice.Thread} {slice.Name}: {slice.Milliseconds:F0} ms");
        }
    }

    private static string Thread(JsonNode slice) => string.Create(CultureInfo.InvariantCulture, $"{(long?)slice["pid"]}:{(long?)slice["tid"]}");
}
