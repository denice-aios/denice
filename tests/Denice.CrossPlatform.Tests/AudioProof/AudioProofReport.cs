// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Writes one proof run's evidence: report.json, calls.log and the mixer's drained output as mix.f32; or, for the Windows
/// media-element reference pass, reference.json and CEF's capture as media-reference.f32.
/// </summary>
internal static class AudioProofReport
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Writes the evidence files and returns the report.</summary>
    /// <param name="services">The real system services.</param>
    /// <param name="directory">The evidence directory.</param>
    /// <param name="evidence">The run's evidence.</param>
    /// <param name="core">The mixer core.</param>
    /// <param name="facts">OS-specific measured facts.</param>
    /// <param name="mediaReference">The unredirected reference's media-element lead-in (or empty) and its facts.</param>
    /// <param name="precision">The precision of the path the ramps took.</param>
    /// <returns>The report.</returns>
    internal static JsonObject Write(ISystemServices services, string directory, AudioProofDriver.Evidence evidence, MixerCore core, JsonObject facts, AudioProofScore.MediaReference mediaReference, RampAnalysis.Precision precision)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(core);
        services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);
        var report = new JsonObject
        {
            ["cases"] = AudioProofScore.Score(evidence.Left, evidence.Right, mediaReference, precision),
            ["pageResults"] = Results(evidence),
            ["mixer"] = new JsonObject
            {
                ["failure"] = core.Failure,
                ["cycles"] = core.Cycles,
                ["lastCycleFrames"] = core.LastCycleFrames,
                ["speechFramesMixed"] = core.SpeechFramesMixed,
                ["drainedFrames"] = evidence.Left.Length,
                ["sinkErrors"] = new JsonArray([.. evidence.Log.Errors.Select(error => JsonValue.Create(error))]),
                ["sinkStopped"] = evidence.Log.Stopped,
                ["timeline"] = Timeline(evidence),
            },
            ["cpuPaints"] = evidence.CpuPaints,
            ["pageClock"] = new JsonObject { ["hostMinusPageMs"] = evidence.PageOffsetMilliseconds, ["uncertaintyMs"] = evidence.PageOffsetUncertaintyMilliseconds },
            ["speechInMix"] = SpeechSegments(evidence),
            ["counters"] = AudioProofLog.Shared.CounterReport,
            ["facts"] = facts,
        };
        services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(directory, "report.json"), report.ToJsonString(Indented));
        services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(directory, "calls.log"), AudioProofLog.Shared.Events + "\n");
        WriteInterleaved(services, Path.Combine(directory, "mix.f32"), evidence);
        return report;
    }

    /// <summary>
    /// Writes the Windows media-element reference pass's evidence: reference.json and CEF's capture of the page as
    /// media-reference.f32 (interleaved stereo float32, the format DENICE_AUDIO_PROOF_MEDIA_REFERENCE names).
    /// </summary>
    /// <param name="services">The real system services.</param>
    /// <param name="directory">The reference evidence directory.</param>
    /// <param name="evidence">The reference run's evidence, whose sink received CEF's capture.</param>
    /// <param name="facts">OS-specific measured facts.</param>
    /// <returns>The reference report.</returns>
    internal static JsonObject WriteReference(ISystemServices services, string directory, AudioProofDriver.Evidence evidence, JsonObject facts)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(evidence);
        services.FileSystem.GetDirectoryWriter().CreateDirectory(directory);
        string capture = Path.Combine(directory, "media-reference.f32");
        var report = new JsonObject
        {
            ["reference"] = AudioProofScore.MediaReference.FromCapture(evidence.Right, capture, true).Facts,
            ["rightRuns"] = new JsonArray([.. RampAnalysis.Find(evidence.Right).Select(run => new JsonObject { ["position"] = run.Position, ["firstIndex"] = run.FirstIndex, ["contiguous"] = run.Length })]),
            ["capture"] = new JsonObject
            {
                ["channels"] = evidence.Log.Format.Channels,
                ["rate"] = evidence.Log.Format.Rate,
                ["packets"] = evidence.Log.Packets.Count,
                ["frames"] = evidence.Left.Length,
                ["firstPts"] = evidence.Log.PacketTimes.Count > 0 ? evidence.Log.PacketTimes[0] : null,
                ["lastPts"] = evidence.Log.PacketTimes.Count > 0 ? evidence.Log.PacketTimes[^1] : null,
                ["errors"] = new JsonArray([.. evidence.Log.Errors.Select(error => JsonValue.Create(error))]),
                ["timeline"] = Timeline(evidence),
                ["stopped"] = evidence.Log.Stopped,
            },
            ["pageResults"] = Results(evidence),
            ["pageClock"] = new JsonObject { ["hostMinusPageMs"] = evidence.PageOffsetMilliseconds, ["uncertaintyMs"] = evidence.PageOffsetUncertaintyMilliseconds },
            ["counters"] = AudioProofLog.Shared.CounterReport,
            ["facts"] = facts,
        };
        services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(directory, "reference.json"), report.ToJsonString(Indented));
        WriteInterleaved(services, capture, evidence);
        return report;
    }

    /// <summary>
    /// Reads the media-element reference from the unredirected capture named by DENICE_AUDIO_PROOF_MEDIA_REFERENCE (an
    /// interleaved stereo float32 capture: the Linux baseline pass's out-sink.f32, or the Windows reference pass's
    /// media-reference.f32); an empty lead-in when none is named, or when a required complete reference is not complete,
    /// which leaves the media row unaccepted.
    /// </summary>
    /// <param name="services">The real system services.</param>
    /// <param name="requireComplete">Whether the capture must hold the element from its first sample.</param>
    /// <returns>The reference lead-in, or empty, and its facts.</returns>
    internal static AudioProofScore.MediaReference MediaReference(ISystemServices services, bool requireComplete)
    {
        ArgumentNullException.ThrowIfNull(services);
        string? path = services.Environment.GetEnvironmentVariable("DENICE_AUDIO_PROOF_MEDIA_REFERENCE");
        return string.IsNullOrEmpty(path) || !services.FileSystem.GetFileReader().Exists(path)
            ? AudioProofScore.MediaReference.None("DENICE_AUDIO_PROOF_MEDIA_REFERENCE names no capture")
            : AudioProofScore.MediaReference.FromCapture(AudioProofScore.Channel(services.FileSystem.GetFileReader().ReadAllBytes(path), 1), path, requireComplete);
    }

    private static JsonObject Results(AudioProofDriver.Evidence evidence)
    {
        var results = new JsonObject();
        foreach (KeyValuePair<string, string> result in evidence.Results)
        {
            results[result.Key] = Parse(result.Value);
        }

        return results;
    }

    private static void WriteInterleaved(ISystemServices services, string path, AudioProofDriver.Evidence evidence)
    {
        float[] interleaved = new float[evidence.Left.Length * 2];
        for (int frame = 0; frame < evidence.Left.Length; frame++)
        {
            interleaved[2 * frame] = evidence.Left[frame];
            interleaved[(2 * frame) + 1] = evidence.Right[frame];
        }

        services.FileSystem.GetFileWriter().WriteAllBytesAsync(path, MemoryMarshal.AsBytes(interleaved.AsSpan()).ToArray(), CancellationToken.None).GetAwaiter().GetResult();
    }

    private static JsonArray SpeechSegments(AudioProofDriver.Evidence evidence)
    {
        // Speech is mono on both channels; every ramp and tone is on one channel only. A segment is a run of equal, non-silent
        // left and right samples, joined across pauses shorter than 50 ms; its times are host milliseconds, and page times
        // are host times minus pageClock.hostMinusPageMs.
        var segments = new JsonArray();
        long[] starts = new long[evidence.Log.Packets.Count + 1];
        for (int index = 0; index < evidence.Log.Packets.Count; index++)
        {
            starts[index + 1] = starts[index] + evidence.Log.Packets[index].Length;
        }

        int packet = 0;
        long first = -1;
        long last = -1;
        for (long frame = 0; frame < evidence.Left.Length; frame++)
        {
            float left = evidence.Left[frame];
            if (Math.Abs(left) < 1e-3 || Math.Abs(left - evidence.Right[frame]) > 1e-6)
            {
                continue;
            }

            if (first >= 0 && frame - last > 2400)
            {
                segments.Add(Segment(evidence, starts, ref packet, first, last));
                first = -1;
            }

            first = first < 0 ? frame : first;
            last = frame;
        }

        if (first >= 0)
        {
            segments.Add(Segment(evidence, starts, ref packet, first, last));
        }

        return segments;
    }

    private static JsonObject Segment(AudioProofDriver.Evidence evidence, long[] starts, ref int packet, long first, long last)
    {
        double start = Time(evidence, starts, ref packet, first);
        double end = Time(evidence, starts, ref packet, last);
        return new JsonObject { ["startHostMs"] = start, ["endHostMs"] = end, ["startPageMs"] = start - evidence.PageOffsetMilliseconds, ["endPageMs"] = end - evidence.PageOffsetMilliseconds, ["frames"] = last - first + 1 };
    }

    private static double Time(AudioProofDriver.Evidence evidence, long[] starts, ref int packet, long frame)
    {
        while (packet + 1 < starts.Length - 1 && starts[packet + 1] <= frame)
        {
            packet++;
        }

        return evidence.Log.PacketTimes[packet] + ((frame - starts[packet]) * 1000.0 / MixerCore.SampleRate);
    }

    private static JsonNode? Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(json);
        }
    }

    /// <summary>The sink and driver events with their host times, for placing a capture error against the close.</summary>
    /// <param name="evidence">The run.</param>
    /// <returns>The timeline in arrival order.</returns>
    private static JsonArray Timeline(AudioProofDriver.Evidence evidence) =>
        new([.. evidence.Log.Timeline.Select(entry => new JsonObject { ["ms"] = Math.Round(entry.Value, 1), ["event"] = entry.Key })]);
}
