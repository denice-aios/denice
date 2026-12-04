// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Globalization;

namespace Denice.Yaml;

/// <summary>
/// The one form of a message about a line of a Denice YAML document: <c>Line 6: “with” is already on line 5. A key
/// appears once.</c> Every reader and checker of a document names the line this way.
/// </summary>
public static class LineMessage
{
    /// <summary>Writes a message about a line.</summary>
    /// <param name="line">The 1-based line.</param>
    /// <param name="sentence">The problem as one or more whole sentences.</param>
    /// <returns>The message.</returns>
    public static string Format(int line, string sentence) =>
        string.Create(CultureInfo.InvariantCulture, $"Line {line}: {sentence}");

    /// <summary>
    /// Turns a shared rule's problem phrase (no capital, no full stop, as <see cref="YamlScalars"/> returns it) into a
    /// sentence.
    /// </summary>
    /// <param name="phrase">The phrase.</param>
    /// <returns>The phrase with a capital first letter and a full stop.</returns>
    public static string Sentence(string phrase)
    {
        ArgumentException.ThrowIfNullOrEmpty(phrase);
        return string.Concat(phrase[..1].ToUpperInvariant(), phrase.AsSpan(1), ".");
    }
}
