// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.Desktop.Frames;

/// <summary>The desktop's frame and recording counters, and the one sentence that reports them.</summary>
internal sealed class FrameStatistics
{
    private FrameStatistics()
    {
    }

    /// <summary>Gets or sets the frames rendered.</summary>
    internal int Frames { get; set; }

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

    /// <summary>Creates zeroed counters.</summary>
    /// <returns>The counters.</returns>
    internal static FrameStatistics Create() => new();

    /// <summary>Reports the counters and mean timings.</summary>
    /// <param name="audioError">The browser audio failure, if any.</param>
    /// <returns>The report.</returns>
    internal string Describe(string? audioError)
    {
        int frames = Math.Max(1, Frames);
        return string.Create(CultureInfo.InvariantCulture, $"Rendered {Frames} frames. Recorder accepted {CapturedVideoFrames} newly captured frames and encoded {EncodedVideoFrames} frames including holds. Mean GPU render: {RenderMilliseconds / frames:F2} ms; recording capture: {CaptureMilliseconds / frames:F2} ms; held-frame submission: {HeldMilliseconds / frames:F2} ms. Browser audio: {(audioError is { } failure ? "FAILED: " + failure : "no failures.")}");
    }
}
