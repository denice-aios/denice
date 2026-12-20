// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Summarizes a Chromium trace read through the debugging port (Tracing.dataCollected events): where the browser's
/// threads spent their time, and how many of the frames the host asked for reached each step of Chromium's frame
/// pipeline, so a fixture log shows what held up the page's frames and where frames were lost. The longest thread tasks
/// are named with the code that posted them, so a long stall on a thread such as the GPU process's main thread says what
/// ran (#250: a 387 ms CrGpuMain task held a frame of the display's slide). A press's own frame is followed through the
/// pipeline from the press's pointerdown to the paint handed to the host (<see cref="PressPath"/>), so a picture that
/// reaches the recording late says which step held it (#195).
/// </summary>
internal static class TraceSummary
{
    /// <summary>
    /// The trace categories the screen fixtures record: the frame pipeline's, Dawn's and CEF's, and the page's user timing,
    /// which carries the <see cref="MotionMark"/> a move's samples are timed from.
    /// </summary>
    internal const string Categories = "toplevel,cc,gpu,viz,benchmark,blink,blink.user_timing,graphics.pipeline,gpu.capture,gpu.dawn,cef,disabled-by-default-devtools.timeline,disabled-by-default-cc.debug.scheduler.frames";

    /// <summary>
    /// The performance mark the screen page sets where a move's sampling starts: its samples' times count from it, so a
    /// sample's time is a time of the trace (<see cref="JumpCause"/>).
    /// </summary>
    internal const string MotionMark = "denice-motion";

    /// <summary>
    /// The trace categories of a press followed through the pipeline (<see cref="PressPath"/>): <see cref="Categories"/> and
    /// the page's event dispatch (devtools.timeline), which marks the press's pointerdown.
    /// </summary>
    internal const string PressCategories = Categories + ",devtools.timeline";

    /// <summary>
    /// What <see cref="JumpCause"/> says when Chromium's GPU process stalled through a jump (#250). No Unstable flag uses it
    /// yet: neither #250 failure in CI was this stall, so the flag waits for a proven cause.
    /// </summary>
    internal const string GpuProcessStalled = "Chromium's GPU process stalled";

    private const double Microseconds = 1000;

    /// <summary>The shortest GPU-process main-thread task that is a #250 stall, in milliseconds.</summary>
    private const double StallShortest = 200;

    /// <summary>The longest GPU-process main-thread task that is a #250 stall, in milliseconds.</summary>
    private const double StallLongest = 450;

    /// <summary>The shortest wait between the host's frame requests that is the host's gap, in milliseconds.</summary>
    private const double HostGap = 100;

    /// <summary>How long after a press its frames are listed (<see cref="PressFrames"/>), in milliseconds.</summary>
    private const double PressWindowMilliseconds = 400;

    /// <summary>How many of the longest thread tasks are listed with the code that posted them.</summary>
    private const int LongestTasks = 10;

    /// <summary>
    /// The frame steps the frame lines mark, by the thread they run on (a prefix of its name) and their slice name. The
    /// page's main frame is matched on any thread: Chrome_InProcRendererThread in single-process mode, CrRendererMain in
    /// multi-process mode.
    /// </summary>
    private static readonly (string Thread, string Name, string Label)[] Milestones =
    [
        ("Compositor", "Scheduler::BeginFrame", "cc begin"),
        (string.Empty, "ProxyMain::BeginMainFrame", "main frame"),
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

    /// <summary>
    /// The steps a press's frame takes after its pointerdown, by their <see cref="Milestones"/> label, and whether the next
    /// step follows the step's end rather than its start: the capture starts inside the display's draw, and the paint is
    /// handed to the host only once the capture finished.
    /// </summary>
    private static readonly (string Label, bool FromEnd)[] PathSteps =
    [
        ("main frame", true),
        ("activate", true),
        ("display draw", false),
        ("capture", true),
        ("paint to host", false),
    ];

    private static readonly string[] FrameWords = ["frame", "commit", "activat", "draw", "submit", "swap", "present", "paint", "capture", "vsync", "deadline"];

    /// <summary>
    /// Gets the cause of a column's jump during a move, from the trace of the move: when a task of
    /// <see cref="StallShortest"/> to <see cref="StallLongest"/> ms on Chromium's GPU-process main thread (CrGpuMain)
    /// overlapping a Dawn worker task overlaps the jump, Chromium's GPU process stalled (#250, <see cref="GpuProcessStalled"/>);
    /// otherwise, when the host sent no frame request (a begin frame Chromium's display compositor received) for
    /// <see cref="HostGap"/> ms or more through the jump, the host's gap; otherwise no cause found.
    /// </summary>
    /// <param name="events">The protocol events the session read.</param>
    /// <param name="move">Which move of the trace, from 0: the move whose sampling set the trace's <paramref name="move"/>-th <see cref="MotionMark"/>.</param>
    /// <param name="from">When the column left its first value, in ms from the move's mark.</param>
    /// <param name="to">When the column reached its last value, in ms from the move's mark.</param>
    /// <returns>The cause, as the failure names it.</returns>
    internal static string JumpCause(IEnumerable<JsonNode> events, int move, double from, double to)
    {
        (JsonNode[] slices, Span[] spans) = Read(events);
        double[] marks = [.. slices
            .Where(slice => string.Equals((string?)slice["name"], MotionMark, StringComparison.Ordinal) && slice["ts"] is not null)
            .Select(slice => (double)slice["ts"]!)
            .Order()];
        if (move >= marks.Length)
        {
            return "no cause found: the trace has no mark of the move's start";
        }

        double start = marks[move] + (from * Microseconds);
        double end = marks[move] + (to * Microseconds);
        Span[] dawn = [.. spans.Where(span => span.Milliseconds is not null && span.Thread.StartsWith("ThreadPoolForegroundWorker", StringComparison.Ordinal) && string.Equals(span.Name, "DawnPlatformImpl::RunWorkerTask", StringComparison.Ordinal))];
        Span? stall = spans
            .Where(span => span.PostedFrom is not null && string.Equals(span.Thread, "CrGpuMain", StringComparison.Ordinal)
                && span.Milliseconds is >= StallShortest and <= StallLongest
                && span.Start < end && start < End(span)
                && dawn.Any(worker => worker.Start < End(span) && span.Start < End(worker)))
            .MaxBy(span => span.Milliseconds);
        if (stall is not null)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{GpuProcessStalled} {stall.Milliseconds:F0} ms (CrGpuMain task alongside a Dawn worker task, posted from {stall.PostedFrom})");
        }

        double[] begins = [.. spans
            .Where(span => span.Thread.StartsWith("VizCompositor", StringComparison.Ordinal) && string.Equals(span.Name, "ExternalBeginFrameSource::OnBeginFrame", StringComparison.Ordinal))
            .Select(span => span.Start)
            .Order()];
        double gap = begins.Zip(begins.Skip(1), (before, after) => (Before: before, After: after))
            .Where(pair => pair.Before < end && start < pair.After)
            .Select(pair => (pair.After - pair.Before) / Microseconds)
            .DefaultIfEmpty(0)
            .Max();
        return gap >= HostGap
            ? string.Create(CultureInfo.InvariantCulture, $"our host sent no frame requests for {gap:F0} ms")
            : string.Create(CultureInfo.InvariantCulture, $"no cause found in the trace (the longest wait between the host's frame requests through it was {gap:F0} ms)");
    }

    /// <summary>Gets the summary lines: the slices with the most total time, the longest single slices, the longest thread
    /// tasks with the code that posted them, then the frame pipeline (each frame step's count, typical gap and typical
    /// length, and the frame reporter's outcomes).</summary>
    /// <param name="events">The protocol events the session read.</param>
    /// <param name="count">How many lines of the time and longest kinds.</param>
    /// <returns>The lines.</returns>
    internal static IEnumerable<string> Lines(IEnumerable<JsonNode> events, int count)
    {
        (JsonNode[] slices, Span[] spans) = Read(events);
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

        foreach (Span span in complete.Where(span => span.PostedFrom is not null).OrderByDescending(span => span.Milliseconds!.Value).Take(LongestTasks))
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"trace longest task: at {(span.Start - origin) / Microseconds:F0} ms {span.Thread} {span.Name} posted from {span.PostedFrom}: {span.Milliseconds!.Value:F0} ms");
        }

        foreach (string line in FrameLines(spans, slices).Concat(TimelineLines(spans, origin, double.MinValue, double.MaxValue, "trace frame")))
        {
            yield return line;
        }
    }

    /// <summary>
    /// Records Chromium's trace of the given categories while an action runs, and returns the events that trace sent. A
    /// session the run's end closes before the trace arrives gives no events, and says so in the log. The log also says how
    /// long the trace took to come back once it was ended: until its first data, and from there until it was complete, with
    /// how many trace events it held, so a readback that holds up the steps after it is measured.
    /// </summary>
    /// <param name="session">The page's debugging session.</param>
    /// <param name="categories">The trace categories (<see cref="Categories"/> or <see cref="PressCategories"/>).</param>
    /// <param name="during">The action traced.</param>
    /// <param name="stage">Logs a fixture stage.</param>
    /// <param name="clock">The fixture's real clock, which times the readback.</param>
    /// <param name="timeout">The bound on each protocol step.</param>
    /// <returns>The trace's events, or null when it was not collected.</returns>
    internal static async Task<IReadOnlyList<JsonNode>?> RecordAsync(DevToolsSession session, string categories, Func<Task> during, Action<string> stage, TimeProvider clock, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(during);
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(clock);
        int before = session.Events.Count;
        _ = await session.SendAsync("Tracing.start", new JsonObject { ["categories"] = categories, ["transferMode"] = "ReportEvents" }, timeout).ConfigureAwait(false);
        await during().ConfigureAwait(false);
        long ended = clock.GetTimestamp();
        long? firstData = null;
        int traceEvents = 0;
        try
        {
            _ = await session.SendAsync("Tracing.end", [], timeout).ConfigureAwait(false);
            await session.WaitForEventAsync("Tracing.tracingComplete", timeout, message =>
            {
                if (string.Equals((string?)message["method"], "Tracing.dataCollected", StringComparison.Ordinal))
                {
                    firstData ??= clock.GetTimestamp();
                    traceEvents += message["params"]?["value"]?.AsArray().Count ?? 0;
                }
            }).ConfigureAwait(false);
            double total = clock.GetElapsedTime(ended).TotalMilliseconds;
            double waited = firstData is { } first ? clock.GetElapsedTime(ended, first).TotalMilliseconds : total;
            stage(string.Create(CultureInfo.InvariantCulture, $"trace read back in {total:F0} ms after its end: {waited:F0} ms until its first data, {total - waited:F0} ms for {traceEvents} trace events"));
            return [.. session.Events.Skip(before)];
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException)
        {
            stage("trace not collected: " + error.Message);
            return null;
        }
    }

    /// <summary>
    /// Follows the last press in the trace through Chromium's frame pipeline: how long the page's pointerdown handler
    /// took, then when, counted from the pointerdown, and for how long, the first main frame after the handler began, its activation, the
    /// display's next draw, that draw's capture, and the first paint handed to the host
    /// once that capture finished. A step not seen ends the path there.
    /// </summary>
    /// <param name="events">The protocol events of a trace that covers the press.</param>
    /// <returns>One line: the press's path.</returns>
    internal static string PressPath(IEnumerable<JsonNode> events)
    {
        (JsonNode[] slices, Span[] spans) = Read(events);
        if (Press(slices) is not { } press)
        {
            return string.Create(CultureInfo.InvariantCulture, $"press path: the trace has no pointerdown ({slices.Length} events)");
        }

        List<string> steps = [string.Create(CultureInfo.InvariantCulture, $"pointerdown handled in {press.Milliseconds ?? 0:F0} ms")];
        double after = press.Start + ((press.Milliseconds ?? 0) * Microseconds);
        foreach ((string label, bool fromEnd) in PathSteps)
        {
            (string thread, string name, _) = Milestones.First(step => string.Equals(step.Label, label, StringComparison.Ordinal));
            Span? step = spans
                .Where(span => span.Start >= after && span.Thread.StartsWith(thread, StringComparison.Ordinal) && string.Equals(span.Name, name, StringComparison.Ordinal))
                .MinBy(span => span.Start);
            if (step is null)
            {
                steps.Add(label + " not seen");
                break;
            }

            string length = step.Milliseconds is { } milliseconds ? string.Create(CultureInfo.InvariantCulture, $" for {milliseconds:F0} ms") : string.Empty;
            steps.Add(string.Create(CultureInfo.InvariantCulture, $"{label} +{(step.Start - press.Start) / Microseconds:F0} ms{length}"));
            after = step.Start + (fromEnd ? (step.Milliseconds ?? 0) * Microseconds : 0);
        }

        return "press path from its pointerdown: " + string.Join(", ", steps);
    }

    /// <summary>
    /// Gets one line per begin frame in the <see cref="PressWindowMilliseconds"/> after the last press in the trace, as the
    /// trace's frame lines show them, counted from the press's pointerdown.
    /// </summary>
    /// <param name="events">The protocol events of a trace that covers the press.</param>
    /// <returns>The lines; none when the trace has no pointerdown.</returns>
    internal static IEnumerable<string> PressFrames(IEnumerable<JsonNode> events)
    {
        (JsonNode[] slices, Span[] spans) = Read(events);
        return Press(slices) is { } press
            ? TimelineLines(spans, press.Start, press.Start, press.Start + (PressWindowMilliseconds * Microseconds), "press frame")
            : [];
    }

    /// <summary>Gets one line per begin frame Chromium's display compositor received: when it came, and how long after
    /// it each step of that frame happened (the compositor's begin frame, the page's main frame, activation, draw or
    /// no frame, the display's deadline and draw, the capture, the paint handed to the host, and the browser's main
    /// thread running tasks, which it does only inside the host's pump).</summary>
    private static IEnumerable<string> TimelineLines(Span[] spans, double origin, double from, double to, string label)
    {
        const int Frames = 60;
        double[] begins = [.. spans
            .Where(span => span.Thread.StartsWith("VizCompositor", StringComparison.Ordinal) && string.Equals(span.Name, "ExternalBeginFrameSource::OnBeginFrame", StringComparison.Ordinal))
            .Select(span => span.Start)
            .Order()];
        Span[] steps = [.. spans.Where(span => Milestones.Any(step => span.Thread.StartsWith(step.Thread, StringComparison.Ordinal) && string.Equals(span.Name, step.Name, StringComparison.Ordinal))).OrderBy(span => span.Start)];
        int first = Array.FindIndex(begins, start => start >= from);
        for (int frame = Math.Max(first, 0); first >= 0 && frame < Math.Min(begins.Length, first + Frames) && begins[frame] <= to; frame++)
        {
            double start = begins[frame];
            bool last = frame + 1 == begins.Length;
            double end = last ? double.MaxValue : begins[frame + 1];
            IEnumerable<string> marks = steps
                .Where(span => span.Start >= start && span.Start < end)
                .GroupBy(span => Milestones.First(step => span.Thread.StartsWith(step.Thread, StringComparison.Ordinal) && string.Equals(span.Name, step.Name, StringComparison.Ordinal)).Label, StringComparer.Ordinal)
                .Select(group => string.Create(CultureInfo.InvariantCulture, $"{group.Key} +{(group.Min(span => span.Start) - start) / Microseconds:F0}{(group.Count() > 1 ? "x" + group.Count().ToString(CultureInfo.InvariantCulture) : string.Empty)}"));
            string next = last ? "last" : string.Create(CultureInfo.InvariantCulture, $"next +{(end - start) / Microseconds:F0}");
            yield return string.Create(CultureInfo.InvariantCulture, $"{label} at {(start - origin) / Microseconds:F0} ms: {string.Join(", ", marks)}; {next}");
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

    /// <summary>Reads a trace's slices from its Tracing.dataCollected events, and their spans with each thread's name.</summary>
    private static Trace Read(IEnumerable<JsonNode> events)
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

        return new Trace(slices, [.. Spans(slices, slice => threads.GetValueOrDefault(ThreadId(slice), ThreadId(slice)))]);
    }

    /// <summary>Gets the last pointerdown the page dispatched in the trace (devtools.timeline's EventDispatch), or null.</summary>
    private static Span? Press(JsonNode[] slices) => slices
        .Where(slice => string.Equals(Phase(slice), "X", StringComparison.Ordinal)
            && string.Equals((string?)slice["name"], "EventDispatch", StringComparison.Ordinal)
            && string.Equals((string?)slice["args"]?["data"]?["type"], "pointerdown", StringComparison.Ordinal)
            && slice["ts"] is not null)
        .Select(slice => new Span("page", "pointerdown", (double)slice["ts"]!, slice["dur"] is null ? null : (double)slice["dur"]! / Microseconds, null))
        .MaxBy(span => span.Start);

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
                    yield return new Span(thread(slice), name, start, slice["dur"] is null ? null : (double)slice["dur"]! / Microseconds, PostingCode(slice));
                    break;
                case "i" or "I" or "n":
                    yield return new Span(thread(slice), name, start, null, null);
                    break;
                case "B" or "b":
                    Open(open, Key(slice)).Push(slice);
                    break;
                case "E" or "e":
                    if (open.TryGetValue(Key(slice), out Stack<JsonNode>? begun) && begun.TryPop(out JsonNode? begin))
                    {
                        double from = (double)begin["ts"]!;
                        yield return new Span(thread(begin), (string?)begin["name"] ?? name, from, (start - from) / Microseconds, PostingCode(begin));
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

    private static double End(Span span) => span.Start + (span.Milliseconds!.Value * Microseconds);

    private static double Median(double[] values)
    {
        if (values.Length == 0)
        {
            return 0;
        }

        double[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }

    /// <summary>Gets the code that posted a thread task, as Chromium's toplevel task slices carry it, or null.</summary>
    private static string? PostingCode(JsonNode slice) => (string?)slice["args"]?["src_func"] is { } function
        ? (string?)slice["args"]?["src_file"] + " " + function
        : null;

    private static string Phase(JsonNode slice) => (string?)slice["ph"] ?? string.Empty;

    private static string ThreadId(JsonNode slice) => string.Create(CultureInfo.InvariantCulture, $"{(long?)slice["pid"]}:{(long?)slice["tid"]}");

    /// <summary>Gets whether a slice is a step of the frame pipeline: begin frames, main frames, commits, activations,
    /// draws, submissions, swaps, presentations, paints and captures.</summary>
    private static bool FrameStep(string name) => FrameWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

    private sealed record Span(string Thread, string Name, double Start, double? Milliseconds, string? PostedFrom);

    /// <summary>A trace's slices, and their spans with each thread's name.</summary>
    private sealed record Trace(JsonNode[] Slices, Span[] Timed);
}
