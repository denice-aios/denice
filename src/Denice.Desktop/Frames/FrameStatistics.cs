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
    private readonly Lock _seconds = new();
    private readonly List<long[]> _perSecond = [];
    private readonly List<(double Milliseconds, string Line)> _longest = [];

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
        }
    }

    /// <summary>Counts one browser frame asked for (a begin-frame sent to Chromium) at that time of the run's frame clock.</summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    internal void BrowserFrameAsked(TimeSpan at) => Count(at, Asked, 1);

    /// <summary>
    /// Counts one browser frame imported at that time of the run's frame clock, with how long the main thread spent on it:
    /// the whole import, the GPU copy's wait included, and the part spent waiting for a free picture.
    /// </summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    /// <param name="imported">The import's time on the main thread.</param>
    /// <param name="waited">The part of it spent waiting for the GPU to free a picture.</param>
    internal void BrowserFrameImported(TimeSpan at, TimeSpan imported, TimeSpan waited)
    {
        Count(at, Imported, 1);
        Count(at, ImportMilliseconds, (long)imported.TotalMilliseconds);
        Count(at, ImportWaitMilliseconds, (long)waited.TotalMilliseconds);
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
    /// for once per rendered frame, so an interval this long is also a pause in the page's own animation frames (#250).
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
}
