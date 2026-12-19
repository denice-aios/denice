// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Scores the ramp runs of one mix against the case table, left then right channel, in the order the page plays them.
/// Every row needs one whole exact ramp, except the media element: Chromium's media-element path fades its first 240
/// samples in, so that row is accepted when all 19,200 of its samples equal Chromium's fade model bit for bit
/// (<see cref="RampAnalysis.FadeModel"/>, approved by Tim 2026-11-28): the faded samples at their exact positions, then the
/// exact ramp to the end. Missing, shifted, doubled or unfaded samples fail. An unredirected reference (Linux: the baseline's
/// sink capture; Windows: CEF's own capture without redirection) is compared too and recorded as evidence only.
/// </summary>
internal static class AudioProofScore
{
    /// <summary>The verdict when a capture had no error.</summary>
    internal const string NoCaptureError = "none";

    /// <summary>The verdict for errors proven to be teardown of a complete capture.</summary>
    internal const string TeardownAfterCompleteCapture = "teardown after complete capture";

    /// <summary>The left-channel rows, in play order.</summary>
    internal static readonly string[] LeftCases = ["cold ramp, 1 s after the first context", "after 3 s silence, same context", "after 3 s silence, new context", "cross-site navigation, new document", "final ramp, shutdown right after"];

    /// <summary>The right-channel rows, in play order.</summary>
    internal static readonly string[] RightCases = ["new AudioContext while another plays", "media element while another plays", "explicit device"];

    private const int MediaRow = 1;

    /// <summary>Scores one mix.</summary>
    /// <param name="left">The mixed left channel.</param>
    /// <param name="right">The mixed right channel.</param>
    /// <param name="mediaReference">The unredirected reference's media-element lead-in (empty when none was given or it was
    /// rejected) and what the report records about the reference.</param>
    /// <param name="precision">The precision of the path the ramps took.</param>
    /// <returns>One JSON object per row.</returns>
    internal static JsonArray Score(float[] left, float[] right, MediaReference mediaReference, RampAnalysis.Precision precision)
    {
        var cases = new JsonArray();
        Add(cases, LeftCases, left, RampAnalysis.Find(left, precision), "left", mediaRow: -1, null, precision);
        Add(cases, RightCases, right, RampAnalysis.Find(right, precision), "right", MediaRow, mediaReference, precision);
        return cases;
    }

    /// <summary>
    /// Classifies a capture's errors. An error counts as teardown only when it arrived after the driver requested the close
    /// and no packet arrived after it. Packets between the close request and the stream's teardown are ordinary: CEF keeps
    /// delivering one every 21.3 ms until the stream is torn down 5 to 8 ms after the request (issue #245). Anything else is
    /// unexplained and stays a failure. Gaps between packets are Chromium's own playback, not an error of the capture: see
    /// <see cref="FindCaptureGaps"/>.
    /// </summary>
    /// <param name="afterCloseRequest">For each error, whether it arrived after the close request.</param>
    /// <param name="packetsAtError">For each error, the packets received when it arrived.</param>
    /// <param name="packetsAtCloseRequest">The packets received when the close was requested; null if it never was.</param>
    /// <param name="packets">The packets received in all.</param>
    /// <returns><see cref="NoCaptureError"/>, <see cref="TeardownAfterCompleteCapture"/>, or "unexplained: …".</returns>
    internal static string ClassifyCaptureErrors(IReadOnlyList<bool> afterCloseRequest, IReadOnlyList<int> packetsAtError, int? packetsAtCloseRequest, int packets)
    {
        if (afterCloseRequest.Count == 0)
        {
            return NoCaptureError;
        }

        if (packetsAtCloseRequest is null)
        {
            return "unexplained: an error arrived and the close was never requested";
        }

        for (int error = 0; error < afterCloseRequest.Count; error++)
        {
            if (!afterCloseRequest[error])
            {
                return $"unexplained: error {error} arrived before the close request, after {packetsAtError[error]} packets";
            }

            if (packetsAtError[error] != packets)
            {
                return $"unexplained: {packets - packetsAtError[error]} packets arrived after error {error}";
            }
        }

        return TeardownAfterCompleteCapture;
    }

    /// <summary>
    /// Finds the gaps in a capture: each packet whose presentation time does not follow the previous one by that packet's
    /// duration within 1 ms (pts are whole milliseconds). Unredirected, a gap is Chromium's own playback dropping audio, so
    /// the reference pass records gaps as evidence and does not fail on them.
    /// </summary>
    /// <param name="pts">Each packet's presentation time in milliseconds.</param>
    /// <param name="frames">Each packet's frame count.</param>
    /// <param name="rate">The sample rate.</param>
    /// <returns>One description per gap, in packet order; empty when the capture is contiguous.</returns>
    internal static string[] FindCaptureGaps(IReadOnlyList<long> pts, IReadOnlyList<int> frames, int rate)
    {
        var gaps = new List<string>();
        for (int packet = 1; packet < pts.Count; packet++)
        {
            double expected = frames[packet - 1] * 1000.0 / rate;
            if (Math.Abs(pts[packet] - pts[packet - 1] - expected) > 1)
            {
                gaps.Add($"packet {packet} starts {pts[packet] - pts[packet - 1]} ms after the previous one, which lasted {expected:F1} ms");
            }
        }

        return [.. gaps];
    }

    /// <summary>Reads the right or left channel of an interleaved stereo float32 capture (mix.f32, a parec capture).</summary>
    /// <param name="bytes">The capture.</param>
    /// <param name="channel">0 for left, 1 for right.</param>
    /// <returns>The channel.</returns>
    internal static float[] Channel(byte[] bytes, int channel)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, bytes.Length / 8 * 8));
        float[] result = new float[samples.Length / 2];
        for (int frame = 0; frame < result.Length; frame++)
        {
            result[frame] = samples[(2 * frame) + channel];
        }

        return result;
    }

    private static void Add(JsonArray cases, string[] names, float[] samples, IReadOnlyList<RampAnalysis.Run> runs, string channel, int mediaRow, MediaReference? mediaReference, RampAnalysis.Precision precision)
    {
        for (int index = 0; index < Math.Max(names.Length, runs.Count); index++)
        {
            RampAnalysis.Run? run = index < runs.Count ? runs[index] : null;
            var row = new JsonObject
            {
                ["case"] = index < names.Length ? names[index] : "unexpected extra run",
                ["channel"] = channel,
                ["found"] = run is not null,
                ["position"] = run?.Position,
                ["firstIndex"] = run?.FirstIndex,
                ["contiguous"] = run?.Length,
                ["accept"] = run is { Complete: true } && index < names.Length,
            };

            // Only the right channel's media-element row is judged by the fade model; the left channel has none.
            if (index == mediaRow && run is { } media)
            {
                RampAnalysis.LeadInVerdict model = RampAnalysis.CompareLeadIn(samples, media, RampAnalysis.FadeModel(precision), precision);
                row["fadeModel"] = Verdict("Chromium's fade model", model);
                row["accept"] = model.Accepted;
                if (mediaReference is { } reference)
                {
                    row["reference"] = reference.Facts.DeepClone();
                    row["leadIn"] = Verdict(!reference.LeadIn.IsEmpty ? "unredirected reference lead-in (evidence only)" : "no reference given", RampAnalysis.CompareLeadIn(samples, media, reference.LeadIn.Span, precision));
                }
            }

            cases.Add(row);
        }
    }

    private static JsonObject Verdict(string against, RampAnalysis.LeadInVerdict verdict) => new()
    {
        ["against"] = against,
        ["compared"] = verdict.Compared,
        ["matched"] = verdict.Matched,
        ["mismatched"] = verdict.Mismatched,
        ["firstMismatch"] = verdict.FirstMismatch,
        ["detail"] = verdict.Detail,
        ["accept"] = verdict.Accepted,
    };

    /// <summary>The unredirected media-element reference recorded beside the media row as evidence, and what the report records about it.</summary>
    /// <param name="LeadIn">The unredirected reference's lead-in: empty when none was given or a required complete
    /// reference was not complete, which leaves the media row unaccepted.</param>
    /// <param name="Facts">The reference facts for the report.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct MediaReference(ReadOnlyMemory<float> LeadIn, JsonObject Facts)
    {
        /// <summary>Takes the media-element reference from an unredirected capture's right channel.</summary>
        /// <param name="right">The capture's right channel.</param>
        /// <param name="source">Where the capture came from.</param>
        /// <param name="requireComplete">Whether a capture that does not hold the element from its first sample
        /// (<see cref="RampAnalysis.CheckReference"/>) is rejected.</param>
        /// <returns>The reference.</returns>
        internal static MediaReference FromCapture(float[] right, string source, bool requireComplete)
        {
            RampAnalysis.ReferenceCheck check = RampAnalysis.CheckReference(right, RampAnalysis.MediaLeadFrames);
            float[] lead = requireComplete && !check.Complete ? [] : RampAnalysis.ReferenceLeadIn(right, RampAnalysis.MediaLeadFrames);
            return new MediaReference(lead, new JsonObject
            {
                ["present"] = true,
                ["source"] = source,
                ["complete"] = check.Complete,
                ["completeRequired"] = requireComplete,
                ["elementStart"] = check.Start,
                ["detail"] = check.Detail,
                ["leadInSamples"] = lead.Length,
            });
        }

        /// <summary>Gets the reference of a run given none: the media row stays unaccepted.</summary>
        /// <param name="why">Why there is none.</param>
        /// <returns>The empty reference.</returns>
        internal static MediaReference None(string why) => new(ReadOnlyMemory<float>.Empty, new JsonObject { ["present"] = false, ["complete"] = false, ["detail"] = why });
    }
}
