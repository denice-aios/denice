// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Desktop.Audio;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The desktop run's frame and recording counters, and the one sentence that reports them on every OS; once ready has
/// reached the boot show, a sentence gives when, and when its jitter starts, on the frame clock. After a run with
/// frames a second sentence gives each second of the run's frame clock (the browser frames asked for and imported, the frames
/// rendered, captured, dropped and kept off the screen, the main thread's milliseconds importing browser frames and waiting for a free picture, and the milliseconds of browser audio that reached the recording), a third gives the
/// frames thread's longest intervals between two rendered frames and where each one's time went, and the recording's drop trace follows, one line per run of dropped frames, so a
/// video that froze or a page that painted rarely shows when and where its frames stopped, and which part of the frames thread held a frame back.
/// The latest steps of the host's frame loop are kept on the run's clock as well: each rendered frame's parts, each frame request
/// sent to Chromium and each browser frame imported, so a fixture can read the host's side of a moment it pressed
/// (<see cref="Timeline"/>): whether the host held the page's frames then, and in which step (#195, #250).
/// </summary>
internal sealed class FrameStatistics
{
    private const int Asked = 0;
    private const int Imported = 1;
    private const int Rendered = 2;
    private const int Captured = 3;
    private const int Dropped = 4;
    private const int AudioArrived = 5;
    private const int SilenceMarked = 6;
    private const int ScreenSkipped = 7;
    private const int ImportMilliseconds = 8;
    private const int ImportWaitMilliseconds = 9;
    private const int Counters = 10;

    /// <summary>How many of the longest intervals between rendered frames the report keeps.</summary>
    private const int LongestIntervalsKept = 5;

    /// <summary>How many of the latest rendered frames, requests and imports the timeline keeps: over a minute at 60 Hz.</summary>
    private const int TimelineKept = 4096;

    /// <summary>A step of the host's frame loop at least this long is a stall (<see cref="Timeline"/>), in milliseconds.</summary>
    private const double StallMilliseconds = 50;
    private readonly Lock _seconds = new();
    private readonly List<long[]> _perSecond = [];
    private readonly List<(double Milliseconds, string Line)> _longest = [];
    private readonly Queue<TimedFrame> _timedFrames = new();
    private readonly Queue<long> _asks = new();
    private readonly Queue<(long At, double Milliseconds)> _imports = new();

    private FrameStatistics()
    {
    }

    /// <summary>Gets or sets the GPU renderer the run's window composed with.</summary>
    internal string Renderer { get; set; } = string.Empty;

    /// <summary>Gets or sets the frames rendered.</summary>
    internal int Frames { get; set; }

    /// <summary>Gets or sets the browser GPU frames imported.</summary>
    internal long Imports { get; set; }

    /// <summary>Gets or sets the total GPU render time in milliseconds.</summary>
    internal double RenderMilliseconds { get; set; }

    /// <summary>Gets or sets the total time capturing and submitting new recording frames, in milliseconds.</summary>
    internal double CaptureMilliseconds { get; set; }

    /// <summary>Gets or sets the captured frames the recorder accepted: the frames that reached the video.</summary>
    internal long CapturedVideoFrames { get; set; }

    /// <summary>Gets or sets the frames dropped while the encoder was busy.</summary>
    internal long DroppedVideoFrames { get; set; }

    /// <summary>Gets or sets the recording's pixel size, empty without a recording.</summary>
    internal SKSizeI RecordingSize { get; set; }

    /// <summary>Gets or sets the recording's drop trace (the pipeline's DropTrace), empty without drops.</summary>
    internal IReadOnlyList<string> DropTrace { get; set; } = [];

    /// <summary>
    /// Gets when ready reached the boot show, in seconds of the run's frame clock, which is the recording's timeline; null
    /// before ready.
    /// </summary>
    internal double? ShowReadySeconds { get; private set; }

    /// <summary>Gets when the boot show's jitter starts, in seconds of the run's frame clock; null before ready.</summary>
    internal double? ShowJitterSeconds { get; private set; }

    /// <summary>Creates zeroed counters.</summary>
    /// <returns>The counters.</returns>
    internal static FrameStatistics Create() => new();

    /// <summary>Zeroes every counter for a new run.</summary>
    internal void Reset()
    {
        Renderer = string.Empty;
        Frames = 0;
        Imports = 0;
        RenderMilliseconds = 0;
        CaptureMilliseconds = 0;
        CapturedVideoFrames = 0;
        DroppedVideoFrames = 0;
        RecordingSize = default;
        DropTrace = [];
        ShowReadySeconds = null;
        ShowJitterSeconds = null;
        lock (_seconds)
        {
            _perSecond.Clear();
            _longest.Clear();
            _timedFrames.Clear();
            _asks.Clear();
            _imports.Clear();
        }
    }

    /// <summary>Counts one browser frame asked for (a begin-frame sent to Chromium) at that time of the run's frame clock.</summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    /// <param name="timestamp">The same moment on the run's clock, for the timeline.</param>
    internal void BrowserFrameAsked(TimeSpan at, long timestamp)
    {
        Count(at, Asked, 1);
        lock (_seconds)
        {
            Keep(_asks, timestamp);
        }
    }

    /// <summary>
    /// Counts one browser frame imported at that time of the run's frame clock, with how long the main thread spent on it:
    /// the whole import, the GPU copy's wait included, and the part spent waiting for a free picture.
    /// </summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    /// <param name="imported">The import's time on the main thread.</param>
    /// <param name="waited">The part of it spent waiting for the GPU to free a picture.</param>
    /// <param name="started">When the import started on the run's clock, for the timeline.</param>
    internal void BrowserFrameImported(TimeSpan at, TimeSpan imported, TimeSpan waited, long started)
    {
        Count(at, Imported, 1);
        Count(at, ImportMilliseconds, (long)imported.TotalMilliseconds);
        Count(at, ImportWaitMilliseconds, (long)waited.TotalMilliseconds);
        lock (_seconds)
        {
            Keep(_imports, (started, imported.TotalMilliseconds));
        }
    }

    /// <summary>
    /// Counts one rendered frame at that time of the run's frame clock, with what the recording did with it and whether it
    /// reached the screen.
    /// </summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    /// <param name="captured">The captured frames the recording accepted with it (0 or 1).</param>
    /// <param name="dropped">The frames the recording dropped with it.</param>
    /// <param name="toScreen">Whether it was presented, or the screen was skipped while the GPU was behind.</param>
    internal void FrameRendered(TimeSpan at, long captured, long dropped, bool toScreen)
    {
        Count(at, Rendered, 1);
        Count(at, ScreenSkipped, toScreen ? 0 : 1);
        Count(at, Captured, captured);
        Count(at, Dropped, dropped);
    }

    /// <summary>
    /// Counts the browser audio sample frames that reached the recording's thread at that time of the run's frame clock: the
    /// recording's audio track can only advance as they arrive, and a muxer that interleaves holds video back until it does.
    /// </summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    /// <param name="sampleFrames">The sample frames that arrived.</param>
    internal void AudioArrivedAt(TimeSpan at, int sampleFrames) => Count(at, AudioArrived, sampleFrames);

    /// <summary>
    /// Counts how far the mixer's silence marks moved the end of its silence, as they reached the recording's thread at that
    /// time of the run's frame clock. With no audio arriving either, a second with none is a second the mixer did not run.
    /// </summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    /// <param name="milliseconds">How far the end of the silence moved.</param>
    internal void SilenceMarkedAt(TimeSpan at, long milliseconds) => Count(at, SilenceMarked, milliseconds);

    /// <summary>
    /// Keeps the interval from one rendered frame's start to the next one's on the frames thread when it is among the
    /// <see cref="LongestIntervalsKept"/> longest, with where its time went: the earlier frame's layout, present and
    /// recording, then the frames thread's posted work and the rest of its wait for the next frame. The page's frames are asked
    /// for on the frame clock's own schedule, not once per rendered frame, so such an interval no longer pauses the page's
    /// own animation frames (#250); it is a gap in the screen and the recording.
    /// </summary>
    /// <param name="from">The earlier frame's time on the run's frame clock.</param>
    /// <param name="to">The later frame's time on the run's frame clock.</param>
    /// <param name="earlier">How long the earlier frame's parts took on the frames thread.</param>
    /// <param name="work">The milliseconds of posted work the frames thread ran between the two frames.</param>
    /// <param name="waiting">The rest of the time between the earlier frame's end and the later frame's start, in milliseconds: the frames thread's sleeps and wake-ups, and the slots it found already rendered.</param>
    internal void FrameInterval(TimeSpan from, TimeSpan to, FrameTiming earlier, double work, double waiting)
    {
        double milliseconds = earlier.LayoutMilliseconds + earlier.PresentMilliseconds + earlier.RecordMilliseconds + work + waiting;
        lock (_seconds)
        {
            if (_longest.Count == LongestIntervalsKept && milliseconds <= _longest[^1].Milliseconds)
            {
                return;
            }

            string line = string.Create(CultureInfo.InvariantCulture, $"{from.TotalSeconds:F3}-{to.TotalSeconds:F3} s {milliseconds:F0} ms = {earlier.LayoutMilliseconds:F0} + {earlier.PresentMilliseconds:F0} {(earlier.ToScreen ? "to screen" : "off screen")} + {earlier.RecordMilliseconds:F0} + {work:F0} + {waiting:F0}");
            int at = _longest.FindIndex(kept => kept.Milliseconds < milliseconds);
            _longest.Insert(at < 0 ? _longest.Count : at, (milliseconds, line));
            if (_longest.Count > LongestIntervalsKept)
            {
                _longest.RemoveAt(_longest.Count - 1);
            }
        }
    }

    /// <summary>
    /// Keeps one rendered frame's steps on the timeline (<see cref="Timeline"/>): when it began on the run's clock, its parts,
    /// and the frames thread's posted work and wait before it.
    /// </summary>
    /// <param name="seconds">The frame's time on the run's frame clock.</param>
    /// <param name="began">When the frame began on the run's clock.</param>
    /// <param name="timing">How long its parts took.</param>
    /// <param name="work">The milliseconds of posted work the frames thread ran since the frame before it.</param>
    /// <param name="waiting">The rest of the time since the frame before it ended, in milliseconds; 0 for the run's first frame.</param>
    internal void FrameTimed(double seconds, long began, FrameTiming timing, double work, double waiting)
    {
        lock (_seconds)
        {
            Keep(_timedFrames, new TimedFrame(seconds, began, timing, work, waiting));
        }
    }

    /// <summary>
    /// Describes the host's frame loop from a moment of the run's clock for a length: first every stall of
    /// <see cref="StallMilliseconds"/> or more, naming its step (a rendered frame's layout, present or recording; the frames
    /// thread's posted work or wait before a frame; no frame request sent; no browser frame imported), then each event in
    /// order: rendered frames with their frame-clock time and parts, frame requests sent to Chromium, and browser frames imported.
    /// Times are milliseconds from the moment. Chromium is asked for a frame once per slot of the frame clock, whether or not
    /// the frames thread drew it, so a gap in the requests is the main thread's and a stall of the frames thread is not.
    /// </summary>
    /// <param name="from">The moment on the run's clock, such as a press.</param>
    /// <param name="length">How long after it to describe.</param>
    /// <param name="clock">The run's clock.</param>
    /// <returns>Two sentences: the stalls, then the events.</returns>
    internal string Timeline(long from, TimeSpan length, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        double Since(long at) => clock.GetElapsedTime(from, at).TotalMilliseconds;
        double end = length.TotalMilliseconds;
        TimedFrame[] frames;
        double[] asks;
        (double At, double Milliseconds)[] imports;
        lock (_seconds)
        {
            frames = [.. _timedFrames];
            asks = [.. _asks.Select(Since)];
            imports = [.. _imports.Select(import => (Since(import.At), import.Milliseconds))];
        }

        List<(double At, string Text)> events = [];
        List<(double At, string Text)> stalls = [];
        foreach (TimedFrame frame in frames)
        {
            double began = Since(frame.Began);
            FrameTiming timing = frame.Timing;
            double present = began + timing.LayoutMilliseconds;
            double record = present + timing.PresentMilliseconds;
            double ended = record + timing.RecordMilliseconds;
            double waited = began - frame.WaitingMilliseconds;
            if (ended < 0 || waited - frame.WorkMilliseconds > end)
            {
                continue;
            }

            string seconds = string.Create(CultureInfo.InvariantCulture, $"frame {frame.Seconds:F3} s");
            string screen = timing.ToScreen ? "to screen" : "off screen";
            events.Add((began, string.Create(CultureInfo.InvariantCulture, $"{seconds} {timing.LayoutMilliseconds:F0}/{timing.PresentMilliseconds:F0} {screen}/{timing.RecordMilliseconds:F0}")));
            Stall(stalls, waited - frame.WorkMilliseconds, frame.WorkMilliseconds, "in posted work on the frames thread before " + seconds);
            Stall(stalls, waited, frame.WaitingMilliseconds, "in the frames thread's wait before " + seconds);
            Stall(stalls, began, timing.LayoutMilliseconds, "in layout of " + seconds);
            Stall(stalls, present, timing.PresentMilliseconds, "in present " + screen + " of " + seconds);
            Stall(stalls, record, timing.RecordMilliseconds, "in recording of " + seconds);
        }

        Gaps(stalls, asks, end, "with no frame request sent to Chromium");
        Gaps(stalls, [.. imports.Select(import => import.At)], end, "with no browser frame imported");
        events.AddRange(asks.Where(at => at >= 0 && at <= end).Select(at => (at, "request")));
        events.AddRange(imports.Where(import => import.At >= 0 && import.At <= end).Select(import => (import.At, string.Create(CultureInfo.InvariantCulture, $"import {import.Milliseconds:F0}"))));
        string stalled = stalls.Count == 0
            ? "none"
            : string.Join("; ", stalls.OrderBy(stall => stall.At).Select(stall => string.Create(CultureInfo.InvariantCulture, $"{stall.At:+0;-0} {stall.Text}")));
        string listed = events.Count == 0
            ? "none"
            : string.Join(", ", events.OrderBy(item => item.At).Select(item => string.Create(CultureInfo.InvariantCulture, $"{item.At:+0;-0} {item.Text}")));
        return string.Create(CultureInfo.InvariantCulture, $"Host frame loop for {end:F0} ms from here, stalls of {StallMilliseconds:F0} ms or more: {stalled}. Its steps (ms from here; frame: its frame-clock time, layout/present/recording ms; request: a frame request sent to Chromium; import: a browser frame imported, ms on the main thread): {listed}.");
    }

    /// <summary>Keeps when ready reached the boot show and when its jitter starts, on the run's frame clock.</summary>
    /// <param name="ready">The frame clock's seconds when ready reached the show.</param>
    /// <param name="jitter">The frame clock's seconds the jitter starts at.</param>
    internal void ShowReady(double ready, double jitter)
    {
        ShowReadySeconds = ready;
        ShowJitterSeconds = jitter;
    }

    /// <summary>
    /// Reports the counters and mean timings, the boot show's ready and jitter once ready has reached it, then each second's
    /// counts and the drop trace when there are any.
    /// </summary>
    /// <param name="audioError">The browser audio failure, if any.</param>
    /// <returns>The report.</returns>
    internal string Describe(string? audioError)
    {
        int frames = Math.Max(1, Frames);
        string totals = string.Create(CultureInfo.InvariantCulture, $"Renderer: {(Renderer.Length == 0 ? "none" : Renderer)}. Rendered {Frames} frames; imported {Imports} browser frames. Recorder accepted {CapturedVideoFrames} captured frames into the video at {RecordingSize.Width}x{RecordingSize.Height}; dropped {DroppedVideoFrames} while the encoder was busy. Mean GPU render: {RenderMilliseconds / frames:F2} ms; recording capture: {CaptureMilliseconds / frames:F2} ms. Browser audio: {(audioError is { } failure ? "FAILED: " + failure : "no failures.")}");
        string show = ShowReadySeconds is { } ready && ShowJitterSeconds is { } jitter
            ? string.Create(CultureInfo.InvariantCulture, $" Boot show: ready at {ready:F3} s, jitter at {jitter:F3} s of the frame clock.")
            : string.Empty;
        string perSecond;
        string longest;
        lock (_seconds)
        {
            longest = _longest.Count == 0
                ? string.Empty
                : " Longest intervals between rendered frames on the frames thread (frame clock seconds, milliseconds = the earlier frame's layout + present + recording and signal, then posted work + waiting for the next frame): "
                    + string.Join("; ", _longest.Select(kept => kept.Line))
                    + ".";
            perSecond = _perSecond.Count == 0
                ? string.Empty
                : " Each second (browser frames asked/imported; frames rendered/captured/dropped/screen skipped; main-thread import ms/waiting for a picture ms; audio arrived/silence marked): "
                    + string.Join("; ", _perSecond.Select((counts, second) => string.Create(CultureInfo.InvariantCulture, $"{second}s {counts[Asked]}/{counts[Imported]} {counts[Rendered]}/{counts[Captured]}/{counts[Dropped]}/{counts[ScreenSkipped]} {counts[ImportMilliseconds]}ms/{counts[ImportWaitMilliseconds]}ms {counts[AudioArrived] * 1000 / MixerCore.SampleRate}ms/{counts[SilenceMarked]}ms")))
                    + ".";
        }

        return totals + show + perSecond + longest + string.Concat(DropTrace.Select(line => "\nRecording " + line));
    }

    /// <summary>Adds a stall when a step that started at a time lasted <see cref="StallMilliseconds"/> or more.</summary>
    private static void Stall(List<(double At, string Text)> stalls, double at, double milliseconds, string step)
    {
        if (milliseconds >= StallMilliseconds)
        {
            stalls.Add((at, string.Create(CultureInfo.InvariantCulture, $"{milliseconds:F0} ms {step}")));
        }
    }

    /// <summary>Adds a stall for every gap of <see cref="StallMilliseconds"/> or more between two events that reaches into the window.</summary>
    private static void Gaps(List<(double At, string Text)> stalls, double[] times, double end, string what)
    {
        double[] sorted = [.. times.Order()];
        for (int index = 1; index < sorted.Length; index++)
        {
            if (sorted[index] >= 0 && sorted[index - 1] <= end)
            {
                Stall(stalls, sorted[index - 1], sorted[index] - sorted[index - 1], what);
            }
        }
    }

    /// <summary>Keeps an item, dropping the oldest once <see cref="TimelineKept"/> are kept.</summary>
    private static void Keep<T>(Queue<T> kept, T item)
    {
        if (kept.Count == TimelineKept)
        {
            _ = kept.Dequeue();
        }

        kept.Enqueue(item);
    }

    private void Count(TimeSpan at, int counter, long count)
    {
        if (count == 0)
        {
            return;
        }

        int second = (int)Math.Max(0, at.TotalSeconds);
        lock (_seconds)
        {
            while (_perSecond.Count <= second)
            {
                _perSecond.Add(new long[Counters]);
            }

            _perSecond[second][counter] += count;
        }
    }

    /// <summary>How long one rendered frame's parts took on the frames thread, in milliseconds.</summary>
    /// <param name="LayoutMilliseconds">Laying out the frame, the wait for the frames' lock included.</param>
    /// <param name="PresentMilliseconds">Drawing and presenting it.</param>
    /// <param name="ToScreen">Whether it went to the screen, or the screen was skipped while the GPU was behind.</param>
    /// <param name="RecordMilliseconds">Submitting it to the recording and signalling it.</param>
    internal readonly record struct FrameTiming(double LayoutMilliseconds, double PresentMilliseconds, bool ToScreen, double RecordMilliseconds);

    /// <summary>One rendered frame on the timeline (<see cref="FrameTimed"/>).</summary>
    /// <param name="Seconds">Its time on the run's frame clock.</param>
    /// <param name="Began">When it began on the run's clock.</param>
    /// <param name="Timing">How long its parts took.</param>
    /// <param name="WorkMilliseconds">The frames thread's posted work since the frame before it.</param>
    /// <param name="WaitingMilliseconds">The rest of the time since the frame before it ended.</param>
    private readonly record struct TimedFrame(double Seconds, long Began, FrameTiming Timing, double WorkMilliseconds, double WaitingMilliseconds);
}
