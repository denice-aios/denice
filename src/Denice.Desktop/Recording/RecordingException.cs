// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Recording;

/// <summary>
/// A recording failure: the only exception a video encoder (<see cref="IVideoEncoder"/>) throws once it is created, and
/// the one the recording pipeline reports. After the first accepted frame it becomes the run's recording error; before it,
/// it is a recording-start failure.
/// </summary>
public sealed class RecordingException : IOException
{
    /// <summary>Initializes a new instance of the <see cref="RecordingException"/> class.</summary>
    public RecordingException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="RecordingException"/> class with a message.</summary>
    /// <param name="message">What failed.</param>
    public RecordingException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="RecordingException"/> class with a message and cause.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public RecordingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="RecordingException"/> class with a message and HRESULT.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="hresult">The native result code.</param>
    public RecordingException(string message, int hresult)
        : base(message, hresult)
    {
    }
}
