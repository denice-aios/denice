// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Scripting.Values;

/// <summary>
/// A step that cannot go on while the script runs: a fact with no value, a value of the wrong kind, an action that did
/// not finish. The step is Failed, with this message as its reason.
/// </summary>
public sealed class ScriptStepException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="ScriptStepException"/> class.</summary>
    public ScriptStepException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ScriptStepException"/> class with the reason.</summary>
    /// <param name="message">The reason, as one or more whole sentences.</param>
    public ScriptStepException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ScriptStepException"/> class with the reason and the error that
    /// caused it.
    /// </summary>
    /// <param name="message">The reason, as one or more whole sentences.</param>
    /// <param name="innerException">The error that caused it.</param>
    public ScriptStepException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
