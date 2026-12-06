// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Scripting.Values;

namespace Denice.Runtime;

/// <summary>
/// The facts a diagnostics script may read by name: none yet. The names wait for Tim (script-language page, "Fact names
/// in scripts: Wait for the fact list"), so a script that reads a fact is refused at gate 3 with the fact's line, and
/// no name is made up here. When the names are decided, an adapter over <c>IMachineFacts</c> replaces this.
/// </summary>
internal sealed class NoScriptFacts : IScriptFacts
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NoScriptFacts"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal NoScriptFacts()
    {
    }

    /// <inheritdoc />
    public bool Knows(string name) => false;

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Always: no fact is known, so gate 3 never lets a script read one.</exception>
    public FactReading Read(string name) => throw new InvalidOperationException($"The fact {name} has no name a script may read yet.");
}
