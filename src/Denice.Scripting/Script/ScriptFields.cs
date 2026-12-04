// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Yaml;

namespace Denice.Scripting.Script;

/// <summary>
/// The fields of one part of a script (the script itself, a command, a case), checked at gate 2: only its own keys,
/// and every key it needs. <c>Line 3: if needs test.</c>.
/// </summary>
internal sealed class ScriptFields
{
    private readonly Dictionary<string, YamlEntry> _entries;

    private ScriptFields(Dictionary<string, YamlEntry> entries) => _entries = entries;

    /// <summary>Checks a part's fields.</summary>
    /// <param name="body">The part's value: a mapping, or empty when it has no fields.</param>
    /// <param name="owner">The part as a message names it, such as <c>if</c>.</param>
    /// <param name="ownerLine">The part's line, named when a field it needs is missing.</param>
    /// <param name="required">The fields it needs, in the order they are reported.</param>
    /// <param name="optional">The fields it may have.</param>
    /// <returns>The fields.</returns>
    /// <exception cref="ScriptException">A field is not the part's own, or one it needs is missing.</exception>
    internal static ScriptFields Of(YamlNode body, string owner, int ownerLine, string[] required, string[] optional)
    {
        string[] own = [.. required, .. optional];
        IReadOnlyList<YamlEntry> entries = body switch
        {
            YamlMapping mapping => mapping.Entries,
            YamlEmpty => [],
            _ => throw Shape(body.Line, $"{owner} takes {Words.And(own)}."),
        };
        YamlEntry? stranger = entries.FirstOrDefault(entry => !own.Contains(entry.Key, StringComparer.Ordinal));
        if (stranger is not null)
        {
            throw Shape(stranger.Line, $"{owner} takes {Words.And(own)}, not {stranger.Key}.");
        }

        var fields = new ScriptFields(entries.ToDictionary(entry => entry.Key, StringComparer.Ordinal));
        string? missing = required.FirstOrDefault(key => !fields._entries.ContainsKey(key));
        return missing is null ? fields : throw Shape(ownerLine, $"{owner} needs {missing}.");
    }

    /// <summary>Makes a gate 2 error.</summary>
    /// <param name="line">The line.</param>
    /// <param name="sentence">The problem.</param>
    /// <returns>The error.</returns>
    internal static ScriptException Shape(int line, string sentence) => new(ScriptGate.Shape, line, sentence);

    /// <summary>Gets a field the part needs.</summary>
    /// <param name="key">The field's key, one of the required ones.</param>
    /// <returns>The field.</returns>
    internal YamlEntry Required(string key) => _entries[key];

    /// <summary>Gets a field the part may have.</summary>
    /// <param name="key">The field's key.</param>
    /// <returns>The field, or <see langword="null"/> when the part does not have it.</returns>
    internal YamlEntry? Optional(string key) => _entries.GetValueOrDefault(key);
}
