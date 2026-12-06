// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;

namespace Denice.Desktop.Recording;

/// <summary>
/// The pipeline's browser audio: each desktop's <c>IPlatformBrowserAudioSink</c> members forward the mixer's drained audio
/// here. It keeps the run's first browser audio failure whether or not the run records; while a recording is attached the
/// packets are placed on the recording's timeline and a failure becomes the recording error. A packet the recording cannot
/// take becomes the recording error; later packets are skipped.
/// </summary>
internal sealed partial class RecordingPipeline
{
    private string? _audioError;
    private float _probePrevious;
    private int _channels;
    private int _sampleRate;

    /// <summary>Gets the first browser audio failure of the run, whether or not it recorded.</summary>
    internal string? AudioError => Volatile.Read(ref _audioError);

    /// <summary>
    /// Starts the recording's audio stream when the browser mixer that feeds this pipeline starts. From then on the mixer's
    /// packets, placed where they were produced, define the recording's audio, so video time does not pre-fill silence for
    /// audio the mixer has queued but not yet delivered; gaps and the end of the recording are still silence.
    /// </summary>
    internal void MixerStarted()
    {
        if (!_attached)
        {
            return;
        }

        RequireThread();
        _timeline!.BeginStream();
    }

    /// <summary>Records the stream format and starts a new audio epoch on the recording's timeline.</summary>
    /// <param name="channels">The channel count.</param>
    /// <param name="sampleRate">Samples per second.</param>
    internal void AudioStarted(int channels, int sampleRate)
    {
        _channels = channels;
        _sampleRate = sampleRate;
        if (!_attached)
        {
            return;
        }

        RequireThread();
        _timeline!.BeginStream();
    }

    /// <summary>Places one drained packet on the recording's timeline and appends it, while the recording takes audio.</summary>
    /// <param name="planarSamples">The planar float samples, channel by channel: channel c is the <paramref name="frames"/> samples from c × frames.</param>
    /// <param name="frames">The sample frames per channel.</param>
    /// <param name="pts">The presentation time in milliseconds on the recording clock's timestamp base.</param>
    internal void AudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts)
    {
        if (!CanRecord)
        {
            return;
        }

        RequireThread();
        RecordingAudioTimeline.Placement placement = _timeline!.Place(pts, frames, _sampleRate, _audio!.CommittedPosition);
        float probePeak = 0;
        foreach (float value in planarSamples[..frames])
        {
            probePeak = Math.Max(probePeak, Math.Abs(value));
        }

        if (probePeak > 0.2f && _probePrevious < 0.02f)
        {
            System.Console.Error.WriteLine($"PROBE packet onset pts {pts - (Denice.Desktop.Recording.FrameClock.Nanoseconds(_frames!.OriginTimestamp) / 1_000_000)} ms after origin, placed at {placement.Position * 1000.0 / _sampleRate:F1} ms, trimmed {placement.TrimmedFrames}, committed {_audio.CommittedPosition * 1000.0 / _sampleRate:F1} ms, delivered at {_frames.Elapsed.TotalMilliseconds:F1} ms, frames {frames}");
        }

        _probePrevious = probePeak;
        try
        {
            ServiceLookup.Get<IVideoEncoder>().ThrowIfFailed();
            _audio.Append(planarSamples, _channels, frames, _sampleRate, placement);
            _timeline.Advance(placement.Position, frames);
        }
        catch (IOException exception)
        {
            Fail(WithTimeline(string.Create(CultureInfo.InvariantCulture, $"{exception.Message.TrimEnd('.')}. {RecordingAudioTimeline.DescribePacket(_channels, frames, _sampleRate, pts, placement.Position)}")));
        }
    }

    /// <summary>
    /// Writes silence up to the end of the mixer's silent cycles, while the recording takes audio. The mixer queues no
    /// packets for silence, so without this the track stops at the last sound, and an encoder that interleaves its tracks
    /// (Media Foundation's sink writer, GStreamer's mp4mux) holds the video back until audio arrives.
    /// </summary>
    /// <param name="pts">The end of the silence, in milliseconds on the packets' timestamp base.</param>
    internal void AudioSilentThrough(long pts)
    {
        if (!CanRecord)
        {
            return;
        }

        RequireThread();
        try
        {
            _audio!.AdvanceSilenceTo(_timeline!.SilentThrough(pts));
        }
        catch (IOException exception)
        {
            Fail(WithTimeline(exception.Message));
        }
    }

    /// <summary>Marks the browser stream inactive, so the video's time is silence again.</summary>
    internal void AudioStopped()
    {
        if (!_attached)
        {
            return;
        }

        RequireThread();
        _timeline!.EndStream();
    }

    /// <summary>Keeps a browser audio failure; while a recording is attached it also becomes the recording error.</summary>
    /// <param name="message">The error description.</param>
    internal void AudioFailed(string message)
    {
        // The first browser audio failure of the run is kept whether or not it recorded.
        _ = Interlocked.CompareExchange(ref _audioError, message, null);
        if (!_attached)
        {
            return;
        }

        RequireThread();
        Fail(message);
    }
}
