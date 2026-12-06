// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Yaml;

namespace Denice.Scripting;

/// <summary>
/// A script that failed one of the four gates, so it never starts. The message names the line, as the script-language
/// page shows: <c>Line 5: run must end with end.</c>.
/// </summary>
public sealed class ScriptException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="ScriptException"/> class with no line.</summary>
    public ScriptException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ScriptException"/> class with a message and no line.</summary>
    /// <param name="message">The message.</param>
    public ScriptException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ScriptException"/> class with a message, the error that caused it,
    /// and no line.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The error that caused it.</param>
    public ScriptException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ScriptException"/> class for a gate's problem on a line.</summary>
    /// <param name="gate">The gate the script failed.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="sentence">The problem as one or more whole sentences.</param>
    internal ScriptException(ScriptGate gate, int line, string sentence)
        : base(LineMessage.Format(line, sentence))
    {
        Gate = gate;
        Line = line;
    }

    /// <summary>Initializes a new instance of the <see cref="ScriptException"/> class for text that is not strict YAML.</summary>
    /// <param name="reading">The reader's error, which names the line.</param>
    internal ScriptException(YamlException reading)
        : base(reading.Message, reading)
    {
        Gate = ScriptGate.Reading;
        Line = reading.Line;
    }

    /// <summary>Gets the gate the script failed.</summary>
    public ScriptGate Gate { get; }

    /// <summary>Gets the 1-based line the problem is on, or 0 when the error names no line.</summary>
    public int Line { get; }
}
