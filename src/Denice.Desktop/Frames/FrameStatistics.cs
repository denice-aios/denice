// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>The desktop run's frame and recording counters, and the one sentence that reports them on every OS.</summary>
internal sealed class FrameStatistics
{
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
    }

    /// <summary>Reports the counters and mean timings.</summary>
    /// <param name="audioError">The browser audio failure, if any.</param>
    /// <returns>The report.</returns>
    internal string Describe(string? audioError)
    {
        int frames = Math.Max(1, Frames);
        return string.Create(CultureInfo.InvariantCulture, $"Renderer: {(Renderer.Length == 0 ? "none" : Renderer)}. Rendered {Frames} frames; imported {Imports} browser frames. Recorder accepted {CapturedVideoFrames} newly captured frames and encoded {EncodedVideoFrames} frames including holds at {RecordingSize.Width}x{RecordingSize.Height}; dropped {DroppedVideoFrames} while the encoder was busy. Mean GPU render: {RenderMilliseconds / frames:F2} ms; recording capture: {CaptureMilliseconds / frames:F2} ms; held-frame submission: {HeldMilliseconds / frames:F2} ms. Browser audio: {(audioError is { } failure ? "FAILED: " + failure : "no failures.")}");
    }
}
