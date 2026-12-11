// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Yaml;

namespace Denice.Settings;

/// <summary>
/// Reads and writes <c>settings.yaml</c> in a strict YAML subset, so no YAML library is needed. The subset is one flat mapping of <c>name: value</c> lines:
/// <list type="bullet">
/// <item>blank lines and <c>#</c> comment lines are allowed, and a value may end with a comment after whitespace;</item>
/// <item>a name is written plain, starts the line, and must be a registered setting the file holds (a saved one), at most
/// once;</item>
/// <item>the name is followed by a colon and a space (or the end of the line, which leaves no value and is refused);</item>
/// <item>a value is a plain scalar, a single-quoted scalar (<c>''</c> is a quote), or a double-quoted scalar (only the
/// escapes <c>\"</c> and <c>\\</c>), on one line;</item>
/// <item>everything else is refused with a message naming the line: indentation (nesting), lists, flow style, anchors,
/// aliases and tags, block scalars, complex keys, directives, document markers (so also multiple documents), duplicate
/// names, unknown names, and invalid values.</item>
/// </list>
/// What Denice writes is a header of comments and one <c>name: value</c> line per set setting, all plain scalars that
/// any YAML reader reads the same way. The scalar rules are Denice's one copy in <see cref="YamlScalars"/>, shared with
/// the diagnostics script language; only the flat-subset rules (no indentation, lists, flow style or quoted names) are
/// this file's own.
/// </summary>
internal static class SettingsYaml
{
    private static readonly string[] Header =
    [
        "# Denice settings. Change them through Denice:",
        "#   denice settings                       lists every setting with its value and default",
        "#   denice settings set <name> <value>    changes one",
        "#   denice settings reset <name>          returns one to its default",
        "#   denice settings history               lists earlier settings that loaded, newest first",
        "#   denice settings restore <number>      brings one of them back (0 is every default)",
        "# Only settings that were set are listed here; every other setting has its default.",
        "# Denice rewrites this file on every change, so comments added by hand are not kept.",
    ];

    /// <summary>
    /// Parses the settings file's text into the values it sets, each already validated with the setting's own
    /// <see cref="Setting.Problem"/>.
    /// </summary>
    /// <param name="text">The file's text.</param>
    /// <param name="source">The file's path, named in every error message.</param>
    /// <param name="saved">The settings the file may hold, in the order they are listed.</param>
    /// <returns>The value of each setting the file sets, by name.</returns>
    /// <exception cref="InvalidDataException">The text is outside the subset or sets an invalid value; the message
    /// names the file and the line.</exception>
    internal static IReadOnlyDictionary<string, string> Parse(string text, string source, IReadOnlyList<Setting> saved)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var lineOfName = new Dictionary<string, int>(StringComparer.Ordinal);
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            int number = index + 1;
            string line = lines[index].TrimEnd('\r');
            string content = line.TrimStart(' ', '\t');
            if (content.Length == 0 || content[0] == '#')
            {
                continue;
            }

            string? structural = LineStartProblem(line);
            if (structural is not null)
            {
                throw Error(source, number, structural);
            }

            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0 || (colon + 1 < line.Length && !YamlScalars.IsSpace(line[colon + 1])))
            {
                throw Error(source, number, "expected 'name: value' (a setting name, a colon, a space, then the value)");
            }

            string name = line[..colon].TrimEnd(' ', '\t');
            string rest = line[(colon + 1)..].TrimStart(' ', '\t');
            if (rest.Length == 0 || rest[0] == '#')
            {
                throw Error(source, number, $"{name} has no value; empty values and nested settings are not supported");
            }

            Setting setting = saved.FirstOrDefault(each => string.Equals(each.Name, name, StringComparison.Ordinal))
                ?? throw Error(source, number, UnknownNameProblem(name, saved));
            if (lineOfName.TryGetValue(name, out int first))
            {
                throw Error(source, number, $"{name} is already set on line {first}; each setting may appear only once");
            }

            string? problem = ValueProblem(rest, out string value) ?? setting.Problem(value);

            if (problem is not null)
            {
                throw Error(source, number, problem);
            }

            values[name] = value;
            lineOfName[name] = number;
        }

        return values;
    }

    /// <summary>
    /// Writes the settings file's text: the header comments, then one plain <c>name: value</c> line per set setting in
    /// the order the settings are listed.
    /// </summary>
    /// <param name="values">The value of each set setting, by name; every value is already valid.</param>
    /// <param name="saved">The settings the file may hold, in the order they are listed.</param>
    /// <returns>The file's text, with <c>\n</c> line endings.</returns>
    internal static string Format(IReadOnlyDictionary<string, string> values, IReadOnlyList<Setting> saved)
    {
        var text = new StringBuilder();
        foreach (string line in Header)
        {
            text.Append(line).Append('\n');
        }

        foreach (string name in saved.Select(setting => setting.Name).Where(values.ContainsKey))
        {
            text.Append(name).Append(": ").Append(values[name]).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Describes a name that is not a setting the file holds, listing the names that are.</summary>
    /// <param name="name">The unknown name.</param>
    /// <param name="saved">The settings the file may hold.</param>
    /// <returns>The problem, for a message.</returns>
    internal static string UnknownNameProblem(string name, IReadOnlyList<Setting> saved) =>
        $"'{name}' is not a setting; the settings are {string.Join(", ", saved.Select(setting => setting.Name))}";

    private static InvalidDataException Error(string source, int number, string problem) =>
        new($"{source}, line {number}: {problem}.");

    // What a non-blank, non-comment line may not start with, because it would leave the flat name: value subset.
    private static string? LineStartProblem(string line)
    {
        if (YamlScalars.IsSpace(line[0]))
        {
            return "indented lines are not supported; settings are a flat list of 'name: value' lines with no nesting";
        }

        return YamlScalars.DocumentMarkerProblem(line) ?? IndicatorProblem(line);
    }

    // What a plain name or a plain value may not start with: a YAML indicator that would make a reader see something
    // other than a plain scalar. Lists, flow style and quoted names leave the flat subset; every other indicator is one
    // no Denice YAML accepts (the shared rules).
    private static string? IndicatorProblem(string text)
    {
        if (text[0] == '-' && YamlScalars.EndsWord(text, 1))
        {
            return "lists are not supported; write 'name: value'";
        }

        return text[0] switch
        {
            '[' or '{' => "flow style ('[...]', '{...}') is not supported",
            '\'' or '"' => "quoted setting names are not supported; write the name plain",
            _ => YamlScalars.ReservedIndicatorProblem(text),
        };
    }

    // Reads the non-empty value after "name: " (leading whitespace already removed): a quoted or plain scalar with an
    // optional trailing comment. Returns the problem when it is outside the subset, else null with the value set.
    private static string? ValueProblem(string text, out string value)
    {
        if (text[0] is '"' or '\'')
        {
            return YamlScalars.QuotedScalarProblem(text, 0, out value, out int next)
                ?? YamlScalars.TrailingCommentProblem(text, next, "quote");
        }

        value = string.Empty;
        return IndicatorProblem(text) ?? YamlScalars.PlainScalarProblem(text, out value);
    }
}
