// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Messages;

/// <summary>
/// A request on the core↔screen channel that was refused or could not be answered, with its <see cref="MessageFaults"/>
/// code. A core handler of a screen request throws it to refuse the request; the screen then receives its code and
/// message as an error.
/// </summary>
public sealed class MessageException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="MessageException"/> class: refused, with no reason given.</summary>
    public MessageException()
        : this(MessageFaults.Refused, "The request was refused.")
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MessageException"/> class: refused, with a reason.</summary>
    /// <param name="message">The reason.</param>
    public MessageException(string message)
        : this(MessageFaults.Refused, message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MessageException"/> class: refused, with a reason and its cause.</summary>
    /// <param name="message">The reason.</param>
    /// <param name="innerException">The cause.</param>
    public MessageException(string message, Exception innerException)
        : base(message, innerException) => Code = MessageFaults.Refused;

    /// <summary>Initializes a new instance of the <see cref="MessageException"/> class with a code.</summary>
    /// <param name="code">The <see cref="MessageFaults"/> code.</param>
    /// <param name="message">What went wrong, in words.</param>
    public MessageException(string code, string message)
        : base(message) => Code = code;

    /// <summary>Gets the <see cref="MessageFaults"/> code.</summary>
    public string Code { get; }

    /// <summary>Gets the error as an envelope's content.</summary>
    internal MessageFault Fault => new(Code, Message);
}
