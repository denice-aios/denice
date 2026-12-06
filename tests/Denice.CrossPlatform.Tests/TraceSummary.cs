// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Summarizes a Chromium trace read through the debugging port (Tracing.dataCollected events): where the browser's
/// threads spent their time, and how many of the frames the host asked for reached each step of Chromium's frame
/// pipeline, so a fixture log shows what held up the page's frames and where frames were lost.
/// </summary>
internal static class TraceSummary
{
    private const double Microseconds = 1000;

    private static readonly (string Thread, string Name, string Label)[] Milestones =
    [
        ("Compositor", "Scheduler::BeginFrame", "cc begin"),
        ("Chrome_InProcRendererThread", "ProxyMain::BeginMainFrame", "main frame"),
        ("Compositor", "LayerTreeHostImpl::ActivateSyncTree", "activate"),
        ("Compositor", "ProxyImpl::ScheduledActionDraw", "cc draw"),
        ("Compositor", "LayerTreeHostImpl::DidNotProduceFrame", "cc no frame"),
        ("VizCompositorThread", "DisplayScheduler::OnBeginFrameDeadline", "display deadline"),
        ("VizCompositorThread", "Display::DrawAndSwap", "display draw"),
        ("VizCompositorThread", "Capture", "capture"),
        ("CrBrowserMain", "CefRenderWidgetHostViewOSR::OnAcceleratedPaint", "paint to host"),
        ("CrBrowserMain", "ThreadControllerImpl::RunTask", "browser task"),
        ("ThreadPoolForegroundWorker", "DawnPlatformImpl::RunWorkerTask", "dawn worker"),
    ];

    private static readonly string[] FrameWords = ["frame", "commit", "activat", "draw", "submit", "swap", "present", "paint", "capture", "vsync", "deadline"];

    /// <summary>Gets the summary lines: the slices with the most total time, the longest single slices, then the frame
    /// pipeline (each frame step's count, typical gap and typical length, and the frame reporter's outcomes).</summary>
    /// <param name="events">The protocol events the session read.</param>
    /// <param name="count">How many lines of the time and longest kinds.</param>
    /// <returns>The lines.</returns>
    /// <summary>THROWAWAY (mp-proof): the trace's process priority, visibility and throttling events, one line each.</summary>
    /// <param name="events">The protocol events the session read.</param>
    /// <returns>The lines.</returns>
    internal static IEnumerable<string> ProbeLines(IEnumerable<JsonNode> events)
    {
        JsonNode[] slices = [.. events
            .Where(message => string.Equals((string?)message["method"], "Tracing.dataCollected", StringComparison.Ordinal))
            .SelectMany(message => message["params"]?["value"]?.AsArray() ?? [])
            .OfType<JsonNode>()];
        double origin = slices.Select(slice => (double?)slice["ts"] ?? double.MaxValue).DefaultIfEmpty(0).Min();
        string[] words = ["processpriority", "setpriority", "priority_", "wasshown", "washidden", "setvisible", "pagevisib", "visibilitystate", "is_visible", "backgrounded", "setbackground", "renderer_backgrounded", "frozen", "freeze", "throttlingstate", "timerqueue", "budget", "taskrole", "qos", "occlu", "rendererprocessbackgrounded", "is_hidden", "page_visible", "SetIsHidden"];
        int lines = 0;
        foreach (JsonNode slice in slices)
        {
            string name = (string?)slice["name"] ?? string.Empty;
            string args = slice["args"]?.ToJsonString() ?? string.Empty;
            string text = name + " " + args;
            string category = (string?)slice["cat"] ?? string.Empty;
            if (category.StartsWith("cc", StringComparison.Ordinal) || !words.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)) || lines >= 400)
            {
                continue;
            }

            lines++;
            double ms = (((double?)slice["ts"] ?? origin) - origin) / Microseconds;
            string shortArgs = args.Length > 300 ? args[..300] : args;
            yield return string.Create(CultureInfo.InvariantCulture, $"probe event: at {ms:F0} ms pid {slice["pid"]} tid {slice["tid"]} ph {Phase(slice)} cat {(string?)slice["cat"]} {name} {shortArgs}");
        }

        yield return string.Create(CultureInfo.InvariantCulture, $"probe events: {lines} of {slices.Length}");
    }

    internal static IEnumerable<string> Lines(IEnumerable<JsonNode> events, int count)
    {
        JsonNode[] slices = [.. events
            .Where(message => string.Equals((string?)message["method"], "Tracing.dataCollected", StringComparison.Ordinal))
            .SelectMany(message => message["params"]?["value"]?.AsArray() ?? [])
            .OfType<JsonNode>()];
        Dictionary<string, string> threads = [];
        foreach (JsonNode slice in slices.Where(slice => string.Equals(Phase(slice), "M", StringComparison.Ordinal) && string.Equals((string?)slice["name"], "thread_name", StringComparison.Ordinal)))
        {
            threads[ThreadId(slice)] = (string?)slice["args"]?["name"] ?? "?";
        }

        Span[] spans = [.. Spans(slices, slice => threads.GetValueOrDefault(ThreadId(slice), ThreadId(slice)))];
        Span[] complete = [.. spans.Where(span => span.Milliseconds is not null)];
        if (complete.Length == 0)
        {
            yield return "trace: no complete slices (" + slices.Length.ToString(CultureInfo.InvariantCulture) + " events)";
            yield break;
        }

        double origin = spans.Min(span => span.Start);
        foreach (var group in complete.GroupBy(span => (span.Thread, span.Name)).OrderByDescending(group => group.Sum(span => span.Milliseconds!.Value)).Take(count))
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"trace total: {group.Key.Thread} {group.Key.Name}: {group.Count()} slices, {group.Sum(span => span.Milliseconds!.Value):F0} ms, longest {group.Max(span => span.Milliseconds!.Value):F0} ms");
        }

        foreach (Span span in complete.OrderByDescending(span => span.Milliseconds!.Value).Take(count))
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"trace longest: at {(span.Start - origin) / Microseconds:F0} ms {span.Thread} {span.Name}: {span.Milliseconds!.Value:F0} ms");
        }

        foreach (string line in FrameLines(spans, slices).Concat(TimelineLines(spans, origin)))
        {
            yield return line;
        }
    }

    /// <summary>Gets one line per begin frame Chromium's display compositor received: when it came, and how long after
    /// it each step of that frame happened (the compositor's begin frame, the page's main frame, activation, draw or
    /// no frame, the display's deadline and draw, the capture, the paint handed to the host, and the browser's main
    /// thread running tasks, which it does only inside the host's pump).</summary>
    private static IEnumerable<string> TimelineLines(Span[] spans, double origin)
    {
        const int Frames = 60;
        double[] begins = [.. spans
            .Where(span => span.Thread.StartsWith("VizCompositor", StringComparison.Ordinal) && string.Equals(span.Name, "ExternalBeginFrameSource::OnBeginFrame", StringComparison.Ordinal))
            .Select(span => span.Start)
            .Order()];
        Span[] steps = [.. spans.Where(span => Milestones.Any(step => span.Thread.StartsWith(step.Thread, StringComparison.Ordinal) && string.Equals(span.Name, step.Name, StringComparison.Ordinal))).OrderBy(span => span.Start)];
        for (int frame = 0; frame < Math.Min(begins.Length, Frames); frame++)
        {
            double start = begins[frame];
            bool last = frame + 1 == begins.Length;
            double end = last ? double.MaxValue : begins[frame + 1];
            IEnumerable<string> marks = steps
                .Where(span => span.Start >= start && span.Start < end)
                .GroupBy(span => Milestones.First(step => span.Thread.StartsWith(step.Thread, StringComparison.Ordinal) && string.Equals(span.Name, step.Name, StringComparison.Ordinal)).Label, StringComparer.Ordinal)
                .Select(group => string.Create(CultureInfo.InvariantCulture, $"{group.Key} +{(group.Min(span => span.Start) - start) / Microseconds:F0}{(group.Count() > 1 ? "x" + group.Count().ToString(CultureInfo.InvariantCulture) : string.Empty)}"));
            string next = last ? "last" : string.Create(CultureInfo.InvariantCulture, $"next +{(end - start) / Microseconds:F0}");
            yield return string.Create(CultureInfo.InvariantCulture, $"trace frame at {(start - origin) / Microseconds:F0} ms: {string.Join(", ", marks)}; {next}");
        }
    }

    /// <summary>Gets the frame pipeline lines: every frame step seen at least a few times, by thread, with how many
    /// there were, the typical time between them and the typical length; then the frame reporter's outcomes.</summary>
    private static IEnumerable<string> FrameLines(Span[] spans, JsonNode[] slices)
    {
        const int Few = 3;
        foreach (var group in spans
            .Where(span => FrameStep(span.Name))
            .GroupBy(span => (span.Thread, span.Name))
            .Where(group => group.Count() >= Few)
            .OrderBy(group => group.Key.Thread, StringComparer.Ordinal)
            .ThenByDescending(group => group.Count()))
        {
            double[] starts = [.. group.Select(span => span.Start).Order()];
            double gap = Median([.. starts.Zip(starts.Skip(1), (before, after) => (after - before) / Microseconds)]);
            double[] lengths = [.. group.Where(span => span.Milliseconds is not null).Select(span => span.Milliseconds!.Value)];
            string length = lengths.Length == 0 ? "instant" : string.Create(CultureInfo.InvariantCulture, $"typical length {Median(lengths):F1} ms");
            yield return string.Create(CultureInfo.InvariantCulture, $"trace frames: {group.Key.Thread} {group.Key.Name}: {group.Count()}, typical gap {gap:F1} ms, {length}");
        }

        foreach (var outcome in slices
            .Select(slice => slice["args"]?["chrome_frame_reporter"])
            .OfType<JsonNode>()
            .GroupBy(reporter => ((string?)reporter["state"] ?? "?") + " " + ((string?)reporter["reason"] ?? string.Empty), StringComparer.Ordinal)
            .OrderByDescending(group => group.Count()))
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"trace frame outcome: {outcome.Key.Trim()}: {outcome.Count()}");
        }
    }

    /// <summary>Gets every slice with a start: complete slices, begin and end pairs on a thread, and async pairs by id;
    /// instant events have no length.</summary>
    private static IEnumerable<Span> Spans(JsonNode[] slices, Func<JsonNode, string> thread)
    {
        Dictionary<string, Stack<JsonNode>> open = [];
        foreach (JsonNode slice in slices.Where(slice => slice["ts"] is not null).OrderBy(slice => (double)slice["ts"]!))
        {
            string name = (string?)slice["name"] ?? "?";
            double start = (double)slice["ts"]!;
            switch (Phase(slice))
            {
                case "X":
                    yield return new Span(thread(slice), name, start, slice["dur"] is null ? null : (double)slice["dur"]! / Microseconds);
                    break;
                case "i" or "I" or "n":
                    yield return new Span(thread(slice), name, start, null);
                    break;
                case "B" or "b":
                    Open(open, Key(slice)).Push(slice);
                    break;
                case "E" or "e":
                    if (open.TryGetValue(Key(slice), out Stack<JsonNode>? begun) && begun.TryPop(out JsonNode? begin))
                    {
                        double from = (double)begin["ts"]!;
                        yield return new Span(thread(begin), (string?)begin["name"] ?? name, from, (start - from) / Microseconds);
                    }

                    break;
                default:
                    break;
            }
        }
    }

    private static Stack<JsonNode> Open(Dictionary<string, Stack<JsonNode>> open, string key)
    {
        if (!open.TryGetValue(key, out Stack<JsonNode>? stack))
        {
            stack = new Stack<JsonNode>();
            open[key] = stack;
        }

        return stack;
    }

    /// <summary>Gets the key that pairs a begin with its end: the thread for thread slices; the category, id and name for
    /// async ones.</summary>
    private static string Key(JsonNode slice) => Phase(slice) is "B" or "E"
        ? "thread " + ThreadId(slice)
        : string.Create(CultureInfo.InvariantCulture, $"async {(string?)slice["cat"]} {(slice["id"] ?? slice["id2"])?.ToJsonString()} {(string?)slice["name"]}");

    private static double Median(double[] values)
    {
        if (values.Length == 0)
        {
            return 0;
        }

        double[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }

    private static string Phase(JsonNode slice) => (string?)slice["ph"] ?? string.Empty;

    private static string ThreadId(JsonNode slice) => string.Create(CultureInfo.InvariantCulture, $"{(long?)slice["pid"]}:{(long?)slice["tid"]}");

    /// <summary>Gets whether a slice is a step of the frame pipeline: begin frames, main frames, commits, activations,
    /// draws, submissions, swaps, presentations, paints and captures.</summary>
    private static bool FrameStep(string name) => FrameWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

    private sealed record Span(string Thread, string Name, double Start, double? Milliseconds);
}
