// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Yaml;

/// <summary>
/// A document that is not Denice's strict YAML. The message names the line: <c>Line 6: “with” is already on line 5. A
/// key appears once.</c>.
/// </summary>
public sealed class YamlException : FormatException
{
    /// <summary>Initializes a new instance of the <see cref="YamlException"/> class with no line.</summary>
    public YamlException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="YamlException"/> class with a message and no line.</summary>
    /// <param name="message">The message.</param>
    public YamlException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="YamlException"/> class with a message, the error that caused it, and
    /// no line.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The error that caused it.</param>
    public YamlException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="YamlException"/> class for a problem on a line.</summary>
    /// <param name="line">The 1-based line.</param>
    /// <param name="sentence">The problem as one or more whole sentences.</param>
    public YamlException(int line, string sentence)
        : base(LineMessage.Format(line, sentence))
    {
        Line = line;
    }

    /// <summary>Gets the 1-based line the problem is on, or 0 when the error names no line.</summary>
    public int Line { get; }
}
