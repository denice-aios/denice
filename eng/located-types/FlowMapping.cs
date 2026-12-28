// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Denice.LocatedTypes;

/// <summary>
/// One YAML flow mapping on one line, <c>{key: value, key: [a, b], key: {x: 1}}</c>, its keys in the order added. A key
/// with nothing to say (no value, an empty list, a zero count) is left out, and every list is sorted, so the same facts
/// always give the same line. The values are names, sites and counts, none of which holds a comma, a bracket, a brace or
/// <c>": "</c>, so none is quoted; free text is added as a double-quoted string (<see cref="AddText"/>).
/// </summary>
internal sealed class FlowMapping
{
    // What a plain item may not hold anywhere, or start with.
    private static readonly System.Buffers.SearchValues<char> Special = System.Buffers.SearchValues.Create(",[]{}\"");

    private static readonly char[] Indicators = ['&', '*', '!', '|', '>', '\'', '%', '@', '`', '#', '-', '?'];

    private readonly List<string> entries = [];

    /// <summary>Gets the mapping as one line.</summary>
    /// <returns>The line.</returns>
    public override string ToString() => $"{{{string.Join(", ", entries)}}}";

    /// <summary>Adds a value, unless it is <see langword="null"/>: plain, or double-quoted when a plain value cannot hold it.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns>This mapping.</returns>
    internal FlowMapping Add(string key, string? value) => value is null ? this : Raw(key, Item(value));

    /// <summary>Adds free text, as a double-quoted string, unless it is <see langword="null"/>.</summary>
    /// <param name="key">The key.</param>
    /// <param name="text">The text.</param>
    /// <returns>This mapping.</returns>
    internal FlowMapping AddText(string key, string? text) => text is null ? this : Raw(key, Quoted(text));

    /// <summary>Adds a list, sorted and without repeats, unless it is empty.</summary>
    /// <param name="key">The key.</param>
    /// <param name="values">The values.</param>
    /// <returns>This mapping.</returns>
    internal FlowMapping AddList(string key, IEnumerable<string> values)
    {
        string[] sorted = values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(Item).ToArray();
        return sorted.Length == 0 ? this : Raw(key, $"[{string.Join(", ", sorted)}]");
    }

    /// <summary>Adds a count, unless it is zero.</summary>
    /// <param name="key">The key.</param>
    /// <param name="count">The count.</param>
    /// <returns>This mapping.</returns>
    internal FlowMapping AddCount(string key, int count) => count == 0 ? this : Raw(key, count.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Adds how many times each name occurs, as a mapping in the order given, unless there are none.</summary>
    /// <param name="key">The key.</param>
    /// <param name="order">Every name that may occur, in the order to write them.</param>
    /// <param name="occurrences">The names, once per occurrence.</param>
    /// <returns>This mapping.</returns>
    internal FlowMapping AddCounts(string key, IEnumerable<string> order, IEnumerable<string> occurrences)
    {
        var counts = occurrences.GroupBy(name => name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        string[] written = order.Where(counts.ContainsKey).Select(name => $"{name}: {counts[name]}").ToArray();
        return written.Length == 0 ? this : Raw(key, $"{{{string.Join(", ", written)}}}");
    }

    // A YAML double-quoted string: only the backslash, the double quote and line breaks are escaped.
    private static string Quoted(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal) + "\"";

    // A value or list item as written: plain, or double-quoted when it holds a character a plain item cannot (a type's display name
    // such as "byte[]" or "delegate* unmanaged<int, void>").
    private static string Item(string value) =>
        value.Length == 0 || value.AsSpan().IndexOfAny(Special) >= 0 || Array.IndexOf(Indicators, value[0]) >= 0
        || value.Contains(": ", StringComparison.Ordinal) || value.Contains(" #", StringComparison.Ordinal)
            ? Quoted(value)
            : value;

    private FlowMapping Raw(string key, string written)
    {
        entries.Add($"{key}: {written}");
        return this;
    }
}
