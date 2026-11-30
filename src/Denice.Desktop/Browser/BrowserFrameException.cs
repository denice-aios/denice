// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// A Chromium GPU frame that cannot be imported: a frame the compositor does not accept (its buffer kind, color format or
/// visible rectangle) or one the GPU refuses to import. It is the documented failure of the browser frame callback.
/// </summary>
public sealed class BrowserFrameException : InvalidOperationException
{
    /// <summary>Initializes a new instance of the <see cref="BrowserFrameException"/> class.</summary>
    public BrowserFrameException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="BrowserFrameException"/> class with a message.</summary>
    /// <param name="message">Why the frame cannot be imported.</param>
    public BrowserFrameException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="BrowserFrameException"/> class with a message and cause.</summary>
    /// <param name="message">Why the frame cannot be imported.</param>
    /// <param name="innerException">The cause.</param>
    public BrowserFrameException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
