// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Desktop.Audio;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The desktop run's frame and recording counters, and the one sentence that reports them on every OS; once ready has
/// reached the boot show, a sentence gives when, and when its jitter starts, on the frame clock. After a run with
/// frames a second sentence gives each second of the run's frame clock (the browser frames asked for and imported, the frames
/// rendered, captured and dropped, and the milliseconds of browser audio that reached the recording), and the recording's drop trace follows, one line per run of dropped frames, so a
/// video that froze or a page that painted rarely shows when and where its frames stopped. The stall trace then gives the
/// longest waits of the frames and main threads (<see cref="Stall"/>), so a frozen stretch shows which step held it.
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
    private readonly Lock _seconds = new();
    private readonly List<long[]> _perSecond = [];
    private readonly List<(double Milliseconds, double At, string Line)> _stalls = [];
    private readonly List<(double At, string Line)> _events = [];

    private FrameStatistics()
    {
    }

    /// <summary>Gets the most stalls the stall trace keeps: the longest ones.</summary>
    internal static int MaximumStalls => 20;

    /// <summary>Gets the shortest step the stall trace keeps: longer than eight frame slots.</summary>
    internal static TimeSpan StallThreshold => TimeSpan.FromMilliseconds(150);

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

    /// <summary>Gets or sets the total time submitting held recording frames, in milliseconds.</summary>
    internal double HeldMilliseconds { get; set; }

    /// <summary>Gets or sets the newly captured frames the recorder accepted.</summary>
    internal long CapturedVideoFrames { get; set; }

    /// <summary>Gets or sets the frames the recorder encoded, including held copies.</summary>
    internal long EncodedVideoFrames { get; set; }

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
        HeldMilliseconds = 0;
        CapturedVideoFrames = 0;
        EncodedVideoFrames = 0;
        DroppedVideoFrames = 0;
        RecordingSize = default;
        DropTrace = [];
        ShowReadySeconds = null;
        ShowJitterSeconds = null;
        lock (_seconds)
        {
            _perSecond.Clear();
            _stalls.Clear();
            _events.Clear();
        }
    }

    /// <summary>
    /// Keeps an event of the GPU timeline (a browser frame imported, the GPU busy with a trivial probe), at its time on the
    /// run's frame clock; the first 400 are kept. Thread-safe (diagnostic).
    /// </summary>
    /// <param name="at">The frame clock's elapsed time of the event.</param>
    /// <param name="line">What happened.</param>
    internal void Event(TimeSpan at, string line)
    {
        lock (_seconds)
        {
            if (_events.Count < 400)
            {
                _events.Add((at.TotalSeconds, line));
            }
        }
    }

    /// <summary>
    /// Keeps a step of the frames or main thread that took at least <see cref="StallThreshold"/>, at the time it started on
    /// the run's frame clock; only the <see cref="MaximumStalls"/> longest are kept. Thread-safe.
    /// </summary>
    /// <param name="at">The frame clock's elapsed time when the step started.</param>
    /// <param name="took">How long the step took.</param>
    /// <param name="step">What the step was, and on which thread.</param>
    internal void Stall(TimeSpan at, TimeSpan took, string step)
    {
        if (took < StallThreshold)
        {
            return;
        }

        string line = string.Create(CultureInfo.InvariantCulture, $"stall at {at.TotalSeconds:F3} s: {step} took {took.TotalMilliseconds:F0} ms");
        lock (_seconds)
        {
            _stalls.Add((took.TotalMilliseconds, at.TotalSeconds, line));
            if (_stalls.Count > MaximumStalls)
            {
                _stalls.Remove(_stalls.MinBy(stall => stall.Milliseconds));
            }
        }
    }

    /// <summary>Counts one browser frame asked for (a begin-frame sent to Chromium) at that time of the run's frame clock.</summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    internal void BrowserFrameAsked(TimeSpan at) => Count(at, Asked, 1);

    /// <summary>Counts one browser frame imported at that time of the run's frame clock.</summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    internal void BrowserFrameImported(TimeSpan at) => Count(at, Imported, 1);

    /// <summary>Counts one rendered frame at that time of the run's frame clock, with what the recording did with it.</summary>
    /// <param name="at">The frame clock's elapsed time.</param>
    /// <param name="captured">The newly captured frames the recording accepted with it (0 or 1).</param>
    /// <param name="dropped">The frames the recording dropped with it.</param>
    internal void FrameRendered(TimeSpan at, long captured, long dropped)
    {
        Count(at, Rendered, 1);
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
    /// counts, the drop trace and the stall trace when there are any.
    /// </summary>
    /// <param name="audioError">The browser audio failure, if any.</param>
    /// <returns>The report.</returns>
    internal string Describe(string? audioError)
    {
        int frames = Math.Max(1, Frames);
        string totals = string.Create(CultureInfo.InvariantCulture, $"Renderer: {(Renderer.Length == 0 ? "none" : Renderer)}. Rendered {Frames} frames; imported {Imports} browser frames. Recorder accepted {CapturedVideoFrames} newly captured frames and encoded {EncodedVideoFrames} frames including holds at {RecordingSize.Width}x{RecordingSize.Height}; dropped {DroppedVideoFrames} while the encoder was busy. Mean GPU render: {RenderMilliseconds / frames:F2} ms; recording capture: {CaptureMilliseconds / frames:F2} ms; held-frame submission: {HeldMilliseconds / frames:F2} ms. Browser audio: {(audioError is { } failure ? "FAILED: " + failure : "no failures.")}");
        string show = ShowReadySeconds is { } ready && ShowJitterSeconds is { } jitter
            ? string.Create(CultureInfo.InvariantCulture, $" Boot show: ready at {ready:F3} s, jitter at {jitter:F3} s of the frame clock.")
            : string.Empty;
        string perSecond;
        string stalls;
        lock (_seconds)
        {
            stalls = string.Concat(_stalls.OrderBy(stall => stall.At).Select(stall => "\nFrame " + stall.Line))
                + string.Concat(_events.OrderBy(item => item.At).Select(item => string.Create(CultureInfo.InvariantCulture, $"\nGPU timeline at {item.At:F3} s: {item.Line}")));
            perSecond = _perSecond.Count == 0
                ? string.Empty
                : " Each second (browser frames asked/imported; frames rendered/captured/dropped; audio arrived/silence marked): "
                    + string.Join("; ", _perSecond.Select((counts, second) => string.Create(CultureInfo.InvariantCulture, $"{second}s {counts[Asked]}/{counts[Imported]} {counts[Rendered]}/{counts[Captured]}/{counts[Dropped]} {counts[AudioArrived] * 1000 / MixerCore.SampleRate}ms/{counts[SilenceMarked]}ms")))
                    + ".";
        }

        return totals + show + perSecond + string.Concat(DropTrace.Select(line => "\nRecording " + line)) + stalls;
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
                _perSecond.Add(new long[SilenceMarked + 1]);
            }

            _perSecond[second][counter] += count;
        }
    }
}
