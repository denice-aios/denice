// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// A browser audio or speech stream the redirection cannot carry into the mix: a format, call sequence or object it does
/// not handle, or speech that cannot reach the mixer. It is the documented failure of the redirection and speech callbacks.
/// </summary>
public sealed class RedirectionException : InvalidOperationException
{
    /// <summary>Initializes a new instance of the <see cref="RedirectionException"/> class.</summary>
    public RedirectionException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="RedirectionException"/> class with a message.</summary>
    /// <param name="message">What cannot be carried and why.</param>
    public RedirectionException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="RedirectionException"/> class with a message and cause.</summary>
    /// <param name="message">What cannot be carried and why.</param>
    /// <param name="innerException">The cause.</param>
    public RedirectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
