// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Text;

namespace Denice.Yaml;

/// <summary>
/// The one copy of Denice's strict YAML scalar rules, shared by every Denice YAML reader (<c>settings.yaml</c> and the
/// diagnostics script language). A scalar is plain, single-quoted (<c>''</c> is a quote) or double-quoted (only the
/// escapes <c>\"</c> and <c>\\</c>), on one line; a comment starts at a <c>#</c> that follows whitespace. The YAML
/// indicators Denice never accepts (anchors, aliases, tags, block scalars, complex keys, directives and the reserved
/// characters) are refused here. Each rule returns the problem as a short phrase (no capital, no full stop) for the
/// reader to place in its own message, or <see langword="null"/> when the text follows the rule.
/// </summary>
public static class YamlScalars
{
    /// <summary>
    /// Decodes a scalar's text into its value: a plain <c>null</c> or <c>~</c> is YAML's null; every other scalar, and any
    /// quoted one (so <c>"null"</c> is the text null), is its text. The one place a Denice YAML reader decides null.
    /// </summary>
    /// <param name="text">The scalar's text, unescaped.</param>
    /// <param name="isQuoted">Whether the scalar was quoted.</param>
    /// <returns>The text, or <see langword="null"/> for YAML's null.</returns>
    public static string? Decode(string text, bool isQuoted)
    {
        ArgumentNullException.ThrowIfNull(text);
        return !isQuoted && text is "null" or "~" ? null : text;
    }

    /// <summary>Gets a value indicating whether a character is YAML white space (a space or a tab).</summary>
    /// <param name="character">The character.</param>
    /// <returns><see langword="true"/> for a space or a tab.</returns>
    public static bool IsSpace(char character) => character is ' ' or '\t';

    /// <summary>
    /// Gets a value indicating whether the first <paramref name="length"/> characters of the text are a whole word: the
    /// text ends there or white space follows.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="length">The length of the word at the start of the text.</param>
    /// <returns><see langword="true"/> when the word ends at <paramref name="length"/>.</returns>
    public static bool EndsWord(string text, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length == length || IsSpace(text[length]);
    }

    /// <summary>
    /// Finds the problem with a line that is a document marker (<c>---</c> or <c>...</c>): a Denice YAML file holds
    /// exactly one document, so it has none.
    /// </summary>
    /// <param name="line">A non-blank line, from its first column.</param>
    /// <returns>The problem, or <see langword="null"/> when the line is not a document marker.</returns>
    public static string? DocumentMarkerProblem(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        bool marker = line.StartsWith("---", StringComparison.Ordinal) || line.StartsWith("...", StringComparison.Ordinal);
        return marker && EndsWord(line, 3)
            ? "document markers ('---', '...') are not supported; the file holds exactly one document"
            : null;
    }

    /// <summary>Finds the first position at or after a position that is not white space.</summary>
    /// <param name="text">The text.</param>
    /// <param name="position">Where to start.</param>
    /// <returns>The position, or the text's length when only white space follows.</returns>
    public static int SkipSpaces(string text, int position)
    {
        ArgumentNullException.ThrowIfNull(text);
        while (position < text.Length && IsSpace(text[position]))
        {
            position++;
        }

        return position;
    }

    /// <summary>
    /// Finds the problem with text that starts with a YAML indicator no Denice YAML accepts at the start of a name or a
    /// value: anchors, aliases and tags, block scalars, directives, a complex key, or a reserved character.
    /// </summary>
    /// <param name="text">The non-empty text of a name or a value, from its first character.</param>
    /// <returns>The problem, or <see langword="null"/> when the text does not start with such an indicator.</returns>
    public static string? ReservedIndicatorProblem(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        if (text[0] == '?' && EndsWord(text, 1))
        {
            return "complex keys ('?') are not supported";
        }

        return text[0] switch
        {
            '&' or '*' or '!' => "anchors, aliases and tags ('&', '*', '!') are not supported",
            '|' or '>' => "block scalars ('|', '>') are not supported; write the value on the same line",
            '%' => "directives ('%') are not supported",
            '@' or '`' or ',' or ']' or '}' => $"'{text[0]}' cannot start a name or a value",
            _ => null,
        };
    }

    /// <summary>
    /// Reads a plain scalar that runs to the end of its line, with an optional trailing comment. The caller has already
    /// refused the indicators that may not start it.
    /// </summary>
    /// <param name="text">The text from the scalar's first character to the end of the line.</param>
    /// <param name="value">The scalar without its comment and trailing white space, or empty when there is a problem.</param>
    /// <returns>The problem, or <see langword="null"/> when the scalar is read.</returns>
    public static string? PlainScalarProblem(string text, out string value)
    {
        ArgumentNullException.ThrowIfNull(text);
        value = string.Empty;
        int comment = CommentStart(text, 1);
        string plain = (comment < 0 ? text : text[..comment]).TrimEnd(' ', '\t');
        string? colon = ColonProblem(plain);
        if (colon is not null)
        {
            return colon;
        }

        value = plain;
        return null;
    }

    /// <summary>
    /// Finds the problem with a plain scalar that holds a colon a YAML reader would take as the start of a mapping.
    /// </summary>
    /// <param name="plain">The plain scalar.</param>
    /// <returns>The problem, or <see langword="null"/> when the scalar holds no such colon.</returns>
    public static string? ColonProblem(string plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        return plain.EndsWith(':') || plain.Contains(": ", StringComparison.Ordinal) || plain.Contains(":\t", StringComparison.Ordinal)
            ? "a value cannot contain ': ' (that would start a nested mapping)"
            : null;
    }

    /// <summary>Finds where a comment starts: the first <c>#</c> at or after a position that follows white space.</summary>
    /// <param name="text">The text.</param>
    /// <param name="start">The first position a comment may start at; it must be at least 1.</param>
    /// <returns>The comment's position, or -1 when there is none.</returns>
    public static int CommentStart(string text, int start)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(start, 1);
        for (int index = start; index < text.Length; index++)
        {
            if (text[index] == '#' && IsSpace(text[index - 1]))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// Reads a one-line quoted scalar: <c>''</c> is a quote inside single quotes; <c>\"</c> and <c>\\</c> are the only
    /// escapes inside double quotes.
    /// </summary>
    /// <param name="text">The line.</param>
    /// <param name="start">The position of the opening quote (<c>'</c> or <c>"</c>).</param>
    /// <param name="value">The unescaped scalar, or empty when there is a problem.</param>
    /// <param name="next">The position just after the closing quote, or the line's length when there is a problem.</param>
    /// <returns>The problem, or <see langword="null"/> when the scalar is read.</returns>
    public static string? QuotedScalarProblem(string text, int start, out string value, out int next)
    {
        ArgumentNullException.ThrowIfNull(text);
        char quote = text[start];
        value = string.Empty;
        next = text.Length;
        var content = new StringBuilder();
        int index = start + 1;
        while (index < text.Length)
        {
            char character = text[index];
            if (character == quote && quote == '\'' && index + 1 < text.Length && text[index + 1] == '\'')
            {
                content.Append('\'');
                index += 2;
            }
            else if (character == quote)
            {
                value = content.ToString();
                next = index + 1;
                return null;
            }
            else if (character == '\\' && quote == '"')
            {
                char? escaped = index + 1 < text.Length ? text[index + 1] : null;
                if (escaped is not ('"' or '\\'))
                {
                    return "the only escapes supported in double quotes are \\\" and \\\\";
                }

                content.Append(escaped.Value);
                index += 2;
            }
            else
            {
                content.Append(character);
                index++;
            }
        }

        return "the quoted value is not closed on this line; values spanning lines are not supported";
    }

    /// <summary>
    /// Finds the problem with what follows a closing quote or bracket at the end of a block value: only white space and
    /// a comment that follows white space may.
    /// </summary>
    /// <param name="text">The line.</param>
    /// <param name="next">The position just after the closing quote or bracket.</param>
    /// <param name="closer">What closed the value, as the message names it: <c>quote</c> or <c>bracket</c>.</param>
    /// <returns>The problem, or <see langword="null"/> when only white space and a comment follow.</returns>
    public static string? TrailingCommentProblem(string text, int next, string closer)
    {
        ArgumentNullException.ThrowIfNull(text);
        string rest = text[next..];
        string trimmed = rest.TrimStart(' ', '\t');
        return trimmed.Length > 0 && (trimmed[0] != '#' || !IsSpace(rest[0]))
            ? $"only a comment may follow the closing {closer}"
            : null;
    }
}
