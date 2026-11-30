// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;

namespace Denice.Desktop.Recording;

/// <summary>
/// Forwards the mixer's drained browser audio to the active recorder, shared by every desktop: each desktop's
/// <c>IPlatformBrowserAudioSink</c> members call these. It keeps the run's first browser audio failure and the recording
/// failure, which the desktop's video path also reports. A packet the recorder cannot take becomes the recording failure;
/// later packets are skipped. Each desktop also submits its video frames and ends its recording through it, so audio and
/// video share one gate and one failure policy.
/// </summary>
internal sealed class RecorderAudioForwarder
{
    /// <summary>The start failure of a recording whose encoder accepted no video frame by the end of the run.</summary>
    internal const string NoVideoFrames = "Recording could not start: the encoder accepted no video frames.";

    private readonly Lock _gate;
    private IRecorderAudio? _recorder;
    private string? _audioError;
    private int _channels;
    private int _sampleRate;

    private RecorderAudioForwarder(Lock gate) => _gate = gate ?? throw new ArgumentNullException(nameof(gate));

    /// <summary>Gets the first browser audio failure of the run, whether or not it recorded.</summary>
    internal string? AudioError => Volatile.Read(ref _audioError);

    /// <summary>Gets or sets the recording failure; callers hold the gate.</summary>
    internal string? RecordingError { get; set; }

    /// <summary>Gets or sets a value indicating whether the recording still accepts audio; callers hold the gate.</summary>
    internal bool IsRecording { get; set; }

    /// <summary>Creates the forwarder guarded by the desktop's recording gate.</summary>
    /// <param name="gate">The gate that also serializes the desktop's video recording.</param>
    /// <returns>The forwarder with no recorder.</returns>
    internal static RecorderAudioForwarder Create(Lock gate) => new(gate);

    /// <summary>Clears both failures at the start of a run.</summary>
    internal void Reset()
    {
        RecordingError = null;
        Volatile.Write(ref _audioError, null);
    }

    /// <summary>Starts forwarding to a newly created recorder; called before the browser starts or with the gate held.</summary>
    /// <param name="recorder">The active recorder.</param>
    internal void Attach(IRecorderAudio recorder)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        _recorder = recorder;
        IsRecording = true;
    }

    /// <summary>Stops forwarding once the recorder is finished; callers hold the gate.</summary>
    internal void Detach()
    {
        IsRecording = false;
        _recorder = null;
    }

    /// <summary>
    /// Submits one video frame with the gate held while the attached recording accepts frames and has no failure. A failure
    /// the recorder reports after it has accepted a frame becomes the recording failure and the run continues without
    /// recording; a failure before its first frame is a recording-start failure and propagates.
    /// </summary>
    /// <param name="append">Submits the frame to the recorder.</param>
    /// <param name="hasVideo">Returns whether the recorder has accepted a video frame.</param>
    /// <param name="isRecorderFailure">Returns whether an exception is the recorder's own failure.</param>
    internal void RecordVideo(Action append, Func<bool> hasVideo, Func<Exception, bool> isRecorderFailure)
    {
        ArgumentNullException.ThrowIfNull(append);
        ArgumentNullException.ThrowIfNull(hasVideo);
        ArgumentNullException.ThrowIfNull(isRecorderFailure);
        lock (_gate)
        {
            if (_recorder is null || !IsRecording || RecordingError is not null)
            {
                return;
            }

            try
            {
                append();
            }
            catch (Exception exception) when (hasVideo() && isRecorderFailure(exception))
            {
                RecordingError = exception.Message;
            }
        }
    }

    /// <summary>
    /// Stops the attached recording taking audio when the run's frames end, before the browser closes. A recording whose
    /// encoder accepted no video frame is a recording-start failure.
    /// </summary>
    /// <param name="videoFrames">The video frames the recorder accepted.</param>
    /// <exception cref="IOException">The recorder accepted no video frame.</exception>
    internal void StopRecording(long videoFrames)
    {
        lock (_gate)
        {
            if (_recorder is null)
            {
                return;
            }

            IsRecording = false;
            if (videoFrames == 0)
            {
                throw new IOException(NoVideoFrames);
            }
        }
    }

    /// <summary>
    /// Finalizes the attached recording with the gate held and detaches it. The recorder's own failure becomes the recording
    /// failure unless one was already kept; the run's result is then a nonzero exit, not an exception.
    /// </summary>
    /// <param name="finish">Finalizes the recorder.</param>
    /// <param name="isRecorderFailure">Returns whether an exception is the recorder's own failure.</param>
    internal void FinishRecording(Action finish, Func<Exception, bool> isRecorderFailure)
    {
        ArgumentNullException.ThrowIfNull(finish);
        ArgumentNullException.ThrowIfNull(isRecorderFailure);
        lock (_gate)
        {
            if (_recorder is null)
            {
                return;
            }

            IsRecording = false;
            try
            {
                finish();
            }
            catch (Exception exception) when (isRecorderFailure(exception))
            {
                RecordingError ??= exception.Message;
            }
            finally
            {
                Detach();
            }
        }
    }

    /// <summary>
    /// Starts the attached recorder's audio stream when the browser mixer that feeds this forwarder starts. From then on the
    /// mixer's packets, placed where they were produced, define the recording's audio, so video time does not pre-fill
    /// silence for audio the mixer has queued but not yet delivered; gaps and the end of the recording are still silence.
    /// </summary>
    internal void MixerStarted()
    {
        lock (_gate)
        {
            _recorder?.BeginAudioStream();
        }
    }

    /// <summary>Records the stream format and starts the recorder's audio stream.</summary>
    /// <param name="channels">The channel count.</param>
    /// <param name="sampleRate">Samples per second.</param>
    internal void Started(int channels, int sampleRate)
    {
        lock (_gate)
        {
            _channels = channels;
            _sampleRate = sampleRate;
            _recorder?.BeginAudioStream();
        }
    }

    /// <summary>Appends one drained packet to the recorder while the recording accepts audio.</summary>
    /// <param name="planarSamples">The planar float samples, channel by channel: channel c is the <paramref name="frames"/> samples from c × frames.</param>
    /// <param name="frames">The sample frames per channel.</param>
    /// <param name="pts">The presentation time in milliseconds on the host clock.</param>
    internal void Packet(ReadOnlySpan<float> planarSamples, int frames, long pts)
    {
        lock (_gate)
        {
            if (_recorder is null || RecordingError is not null || !IsRecording)
            {
                return;
            }

            try
            {
                _recorder.AppendAudio(planarSamples, _channels, frames, _sampleRate, pts);
            }
            catch (IOException exception)
            {
                RecordingError = exception.Message;
            }
        }
    }

    /// <summary>Ends the recorder's audio stream.</summary>
    internal void Stopped()
    {
        lock (_gate)
        {
            _recorder?.EndAudioStream();
        }
    }

    /// <summary>Keeps a browser audio failure; while a recorder is attached it also becomes the recording failure.</summary>
    /// <param name="message">The error description.</param>
    internal void Failed(string message)
    {
        // The first browser audio failure of the run is kept whether or not it recorded; the recording report is unchanged.
        _ = Interlocked.CompareExchange(ref _audioError, message, null);
        lock (_gate)
        {
            if (_recorder is not null)
            {
                RecordingError ??= message;
            }
        }
    }
}
