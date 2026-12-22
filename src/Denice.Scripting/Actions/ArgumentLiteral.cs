// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Scripting.Script;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// An argument's literal, or one part of it, as an action's typed reader reads it at gate 3 (Meaning): its value, the YAML
/// path that names it (<c>card</c>, <c>segments[1].level</c>) and its line, so every refusal names both:
/// <c>Line 9: parameter segments[1].level: is a number greater than 0, not loud.</c>. Lists and records are data, read by
/// explicit code for each action, never by reflection.
/// </summary>
internal sealed class ArgumentLiteral
{
    private readonly IReadOnlyDictionary<string, int> _lines;

    private ArgumentLiteral(ScriptValue value, string path, IReadOnlyDictionary<string, int> lines)
    {
        Value = value;
        Path = path;
        _lines = lines;
    }

    /// <summary>Gets the literal's value.</summary>
    internal ScriptValue Value { get; }

    /// <summary>Gets the YAML path that names the literal, such as <c>segments[1].level</c>.</summary>
    internal string Path { get; }

    /// <summary>Gets the 1-based line the literal is on.</summary>
    internal int Line => _lines[Path];

    /// <summary>Reads a call's argument.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>The argument's literal, named by the argument's name.</returns>
    internal static ArgumentLiteral Of(CallArgument argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        return new ArgumentLiteral(argument.Value, argument.Name, argument.Lines);
    }

    /// <summary>
    /// Refuses a repeated name among parts that each give one: the second use names the first.
    /// <c>parameter segments[2].name: repeats lead, the name of segments[0].</c>.
    /// </summary>
    /// <param name="names">Each part's name literal, in the order written.</param>
    /// <exception cref="ScriptException">A name is given twice.</exception>
    internal static void Distinct(IEnumerable<ArgumentLiteral> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var first = new Dictionary<string, ArgumentLiteral>(StringComparer.Ordinal);
        foreach (ArgumentLiteral name in names)
        {
            string text = name.Value.ToString();
            if (first.TryGetValue(text, out ArgumentLiteral? earlier))
            {
                throw name.Refusal($"repeats {text}, the name of {Parent(earlier.Path)}");
            }

            first.Add(text, name);
        }
    }

    /// <summary>Reads the literal as a list.</summary>
    /// <returns>Each item, named by its place: <c>segments[0]</c>.</returns>
    /// <exception cref="ScriptException">The literal is not a list.</exception>
    internal IReadOnlyList<ArgumentLiteral> Items() => Value.Kind == ScriptValueKind.List
        ? [.. ScriptValue.ItemsOf(Value, Path).Select((item, index) => new ArgumentLiteral(item, $"{Path}[{index}]", _lines))]
        : throw Refused("a list");

    /// <summary>
    /// Reads the literal as a record of fields: every field it needs is given, and no field it does not take. A missing
    /// field is named at the record's line; a field it does not take, at its own.
    /// </summary>
    /// <param name="required">The fields the record needs, in the order a refusal lists them.</param>
    /// <param name="optional">The fields it may have, each one a reader decides about (a field only for some values).</param>
    /// <returns>The fields.</returns>
    /// <exception cref="ScriptException">The literal is not a record, a field is not one it takes, or one it needs is missing.</exception>
    internal ArgumentFields Fields(IReadOnlyList<string> required, IReadOnlyList<string> optional)
    {
        ArgumentNullException.ThrowIfNull(required);
        ArgumentNullException.ThrowIfNull(optional);
        if (Value.Kind != ScriptValueKind.Record)
        {
            throw Refused("a record");
        }

        string[] own = [.. required, .. optional];
        Dictionary<string, ArgumentLiteral> fields = Value.Members.ToDictionary(
            member => member.Key,
            member => new ArgumentLiteral(member.Value, $"{Path}.{member.Key}", _lines),
            StringComparer.Ordinal);
        ArgumentLiteral? stranger = fields.Values.Where(field => !own.Contains(Name(field.Path), StringComparer.Ordinal)).OrderBy(field => field.Line).FirstOrDefault();
        if (stranger is not null)
        {
            throw Refusal($"takes {Words.And([.. own.Select(field => field + ":")])}, not {Name(stranger.Path)}:", stranger.Line);
        }

        string? missing = required.FirstOrDefault(field => !fields.ContainsKey(field));
        return missing is null ? new ArgumentFields(fields) : throw Refusal($"needs {missing}:");
    }

    /// <summary>Makes the refusal of a value the reader does not accept: <c>is a number greater than 0, not loud</c>.</summary>
    /// <param name="accepts">What the reader accepts here.</param>
    /// <returns>The error, at the literal's line.</returns>
    internal ScriptException Refused(string accepts) => Refusal($"is {accepts}, not {Value.Describe()}");

    /// <summary>Makes a refusal of the literal at its line: <c>Line 9: parameter segments[1].level: &lt;sentence&gt;.</c>.</summary>
    /// <param name="sentence">Why, after the literal's name.</param>
    /// <returns>The error.</returns>
    internal ScriptException Refusal(string sentence) => Refusal(sentence, Line);

    // The path a part of a list or record sits in: segments[0] for segments[0].name.
    private static string Parent(string path) => path[..path.LastIndexOf('.')];

    // A field's own name, the last part of its path: name for segments[0].name.
    private static string Name(string path) => path[(path.LastIndexOf('.') + 1)..];

    private ScriptException Refusal(string sentence, int line) => new(ScriptGate.Meaning, line, $"parameter {Path}: {sentence}.");
}
