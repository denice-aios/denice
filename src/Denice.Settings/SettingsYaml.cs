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
/// <item>a name is written plain, starts the line, and must be a declared Local setting, at most once, or one of the
/// exact retired or moved names (<see cref="RetiredNames"/>), whose entry is dropped;</item>
/// <item>the name is followed by a colon and a space (or the end of the line, which leaves no value and is refused);</item>
/// <item>a value is a plain scalar, a single-quoted scalar (<c>''</c> is a quote), or a double-quoted scalar (only the
/// escapes <c>\"</c> and <c>\\</c>), on one line; a plain <c>null</c> or <c>~</c> is null, decoded by the shared scalar
/// rules;</item>
/// <item>everything else is refused with a message naming the line: indentation (nesting), lists, flow style, anchors,
/// aliases and tags, block scalars, complex keys, directives, document markers (so also multiple documents), duplicate
/// names, unknown names, and invalid values.</item>
/// </list>
/// What Denice writes is a header of comments and one <c>name: value</c> line per assigned setting: a plain scalar when
/// every YAML reader reads it back as the same text, otherwise a double-quoted one, and <c>null</c> for null. The scalar
/// rules are Denice's one copy in <see cref="YamlScalars"/>, shared with the diagnostics script language; only the
/// flat-subset rules (no indentation, lists, flow style or quoted names) are this file's own.
/// </summary>
internal static class SettingsYaml
{
    /// <summary>
    /// The exact names of settings that are retired or moved out of this file: their entries are dropped when the file
    /// loads, and any other name that is not a Local setting is still refused.
    /// </summary>
    internal static readonly IReadOnlyList<string> RetiredNames =
    [
        "browser.profile",
        "browser.gpuCopyTimeoutSeconds",
        "webengine.gpuProcess",
        "updates.enabled",
        "updates.checkIntervalHours",
        "updates.channel",
        "recording.size",
    ];

    private static readonly string[] Header =
    [
        "# Denice settings. Change them through Denice:",
        "#   denice settings                       lists every setting with its value and default",
        "#   denice settings set <name> <value>    changes one",
        "#   denice settings null <name>           sets one to null",
        "#   denice settings reset <name>          returns one to its default",
        "# Only settings that were set are listed here; every other setting has its default.",
        "# Denice rewrites this file on every change, so comments added by hand are not kept.",
    ];

    /// <summary>
    /// Parses the settings file's text into the values it assigns, each validated by its own declaration, and the retired
    /// or moved names it still holds.
    /// </summary>
    /// <param name="text">The file's text.</param>
    /// <param name="source">The file's path, named in every error message.</param>
    /// <param name="local">The Local settings the file may hold, in the order they are listed.</param>
    /// <returns>What the file holds.</returns>
    /// <exception cref="InvalidDataException">The text is outside the subset or assigns an invalid value; the message
    /// names the file and the line.</exception>
    internal static SettingsFileContent Parse(string text, string source, IReadOnlyList<Setting> local)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var retired = new List<string>();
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
                throw Error(source, number, $"{name} has no value; write null for null; empty values and nested settings are not supported");
            }

            if (lineOfName.TryGetValue(name, out int first))
            {
                throw Error(source, number, $"{name} is already set on line {first}; each setting may appear only once");
            }

            lineOfName[name] = number;
            if (RetiredNames.Contains(name, StringComparer.Ordinal))
            {
                retired.Add(name);
                continue;
            }

            Setting setting = local.FirstOrDefault(each => string.Equals(each.Name, name, StringComparison.Ordinal))
                ?? throw Error(source, number, SettingsCatalogue.UnknownNameProblemAmong(name, local));
            values[name] = Value(setting, rest, source, number);
        }

        return new SettingsFileContent(values, retired);
    }

    /// <summary>
    /// Writes the settings file's text: the header comments, then one <c>name: value</c> line per assigned setting in the
    /// order the settings are listed.
    /// </summary>
    /// <param name="values">The value of each assigned setting, by name; every value is already valid.</param>
    /// <param name="local">The Local settings the file may hold, in the order they are listed.</param>
    /// <returns>The file's text, with <c>\n</c> line endings.</returns>
    internal static string Format(IReadOnlyDictionary<string, object?> values, IReadOnlyList<Setting> local)
    {
        var text = new StringBuilder();
        foreach (string line in Header)
        {
            text.Append(line).Append('\n');
        }

        foreach (Setting setting in local.Where(setting => values.ContainsKey(setting.Name)))
        {
            text.Append(setting.Name).Append(": ").Append(Scalar(setting.Format(values[setting.Name]))).Append('\n');
        }

        return text.ToString();
    }

    // Reads and validates one entry's value through its declaration, as every other input is.
    private static object? Value(Setting setting, string rest, string source, int number)
    {
        if (ValueProblem(rest, out string? scalar) is { } problem)
        {
            throw Error(source, number, problem);
        }

        return setting.Parse(scalar).Match(value => value, refused => throw Error(source, number, refused));
    }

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
    // optional trailing comment, decoded by the shared scalar rules (a plain null is null). Returns the problem when it
    // is outside the subset, else null with the value set.
    private static string? ValueProblem(string text, out string? value)
    {
        if (text[0] is '"' or '\'')
        {
            string? problem = YamlScalars.QuotedScalarProblem(text, 0, out string quoted, out int next)
                ?? YamlScalars.TrailingCommentProblem(text, next, "quote");
            value = YamlScalars.Decode(quoted, isQuoted: true);
            return problem;
        }

        string plain = string.Empty;
        string? plainProblem = IndicatorProblem(text) ?? YamlScalars.PlainScalarProblem(text, out plain);
        value = YamlScalars.Decode(plain, isQuoted: false);
        return plainProblem;
    }

    // A value as the file writes it: null as null; text every YAML reader reads back unchanged as a plain scalar; any
    // other text double-quoted, with its quotes and backslashes escaped.
    private static string Scalar(string? text)
    {
        if (text is null)
        {
            return "null";
        }

        bool plain = text.Length > 0
            && YamlScalars.Decode(text, isQuoted: false) is not null
            && !YamlScalars.IsSpace(text[0])
            && !YamlScalars.IsSpace(text[^1])
            && IndicatorProblem(text) is null
            && text[0] != '#'
            && YamlScalars.PlainScalarProblem(text, out string read) is null
            && string.Equals(read, text, StringComparison.Ordinal);
        return plain ? text : "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}
