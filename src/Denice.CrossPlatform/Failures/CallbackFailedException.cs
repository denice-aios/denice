// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Failures;

/// <summary>A failure recorded at a native callback, rethrown on the main thread with the original as its cause.</summary>
public sealed class CallbackFailedException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="CallbackFailedException"/> class.</summary>
    public CallbackFailedException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CallbackFailedException"/> class with a message.</summary>
    /// <param name="message">What failed.</param>
    public CallbackFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CallbackFailedException"/> class with a message and cause.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The failure recorded at the callback.</param>
    public CallbackFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CallbackFailedException"/> class for a recorded failure.</summary>
    /// <param name="failure">The recorded failure.</param>
    internal CallbackFailedException(CallbackFailure failure)
        : base($"The native {failure.Site} callback failed: {failure.Message}", failure.Exception)
    {
        Site = failure.Site;
    }

    /// <summary>Gets the callback site the failure was recorded at, when it was rethrown from a recorder.</summary>
    internal CallbackSite? Site { get; }
}
