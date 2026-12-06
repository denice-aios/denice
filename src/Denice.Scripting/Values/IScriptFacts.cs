// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Values;

/// <summary>
/// The machine facts a script's <c>fact</c> reads, by name. The names come from the approved fact list (Tim: "Fact
/// names in scripts: Wait for the fact list"), so the language holds none of its own: it asks this source which names
/// exist (gate 3) and what each reads while the script runs. The source is an adapter over Denice's one place that
/// answers machine questions.
/// </summary>
public interface IScriptFacts
{
    /// <summary>Gets a value indicating whether a fact exists.</summary>
    /// <param name="name">The fact's name, such as <c>os.type</c>.</param>
    /// <returns><see langword="true"/> when a script may read it.</returns>
    bool Knows(string name);

    /// <summary>Reads a fact.</summary>
    /// <param name="name">The fact's name; <see cref="Knows"/> is <see langword="true"/> for it.</param>
    /// <returns>The reading: the value, or Unknown with the reason.</returns>
    FactReading Read(string name);
}
