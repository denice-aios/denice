// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Recording;

/// <summary>
/// Forwards the mixer's drained browser audio to the active recorder, shared by every desktop: each desktop's
/// <c>IPlatformBrowserAudioSink</c> members call these. It keeps the run's first browser audio failure and the recording
/// failure, which the desktop's video path also reports. A packet the recorder cannot take becomes the recording failure;
/// later packets are skipped.
/// </summary>
internal sealed class RecorderAudioForwarder
{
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
    /// <param name="planarFloatPointers">Borrowed pointers to planar float channel samples.</param>
    /// <param name="frames">The sample frames per channel.</param>
    /// <param name="pts">The presentation time in milliseconds on the host clock.</param>
    internal void Packet(nint planarFloatPointers, int frames, long pts)
    {
        lock (_gate)
        {
            if (_recorder is null || RecordingError is not null || !IsRecording)
            {
                return;
            }

            try
            {
                _recorder.AppendAudio(planarFloatPointers, _channels, frames, _sampleRate, pts);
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
