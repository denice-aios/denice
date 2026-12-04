// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;

namespace Denice.Scripting;

/// <summary>Joins words for a message: <c>os or cpu</c>, <c>test, then and else</c>.</summary>
internal static class Words
{
    /// <summary>Joins words with commas and a last <c>and</c>.</summary>
    /// <param name="words">The words, at least one.</param>
    /// <returns>The joined words.</returns>
    internal static string And(IReadOnlyList<string> words) => Join(words, "and");

    /// <summary>Joins words with commas and a last <c>or</c>.</summary>
    /// <param name="words">The words, at least one.</param>
    /// <returns>The joined words.</returns>
    internal static string Or(IReadOnlyList<string> words) => Join(words, "or");

    private static string Join(IReadOnlyList<string> words, string last) =>
        words.Count == 1 ? words[0] : $"{string.Join(", ", words.Take(words.Count - 1))} {last} {words[^1]}";
}
