// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// A failure of the mixer's own audio output device or of its render: the documented failure of the mixer render callback.
/// </summary>
public sealed class AudioDeviceException : InvalidOperationException
{
    /// <summary>Initializes a new instance of the <see cref="AudioDeviceException"/> class.</summary>
    public AudioDeviceException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="AudioDeviceException"/> class with a message.</summary>
    /// <param name="message">What failed.</param>
    public AudioDeviceException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="AudioDeviceException"/> class with a message and cause.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public AudioDeviceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
