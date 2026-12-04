// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Yaml;

/// <summary>
/// Denice's own strict YAML reader for nested documents (Tim, 2026-12-04: "What reads the YAML?: Our own strict
/// reader"). It reads one document into <see cref="YamlNode"/>s that each keep their line:
/// <list type="bullet">
/// <item>block mappings (<c>key: value</c>, a key at most once) and block lists (<c>- item</c>), nested by indenting
/// with spaces; a list may sit at its key's own indentation;</item>
/// <item>flow mappings and lists (<c>{ card: os }</c>, <c>[ a, b ]</c>), nested, each on one line;</item>
/// <item>plain and quoted scalars and comments, by the shared rules in <see cref="YamlScalars"/>.</item>
/// </list>
/// Everything else is refused with a message naming the line: tabs that indent, anchors, aliases, tags, block scalars,
/// complex keys, directives, document markers (so also second documents), duplicate keys and misaligned lines.
/// </summary>
public static class YamlReader
{
    /// <summary>Reads a document.</summary>
    /// <param name="text">The document's text.</param>
    /// <returns>The document's root node.</returns>
    /// <exception cref="YamlException">The text is not Denice's strict YAML; the message names the line.</exception>
    public static YamlNode Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new BlockReader(ContentLines(text)).Document();
    }

    // The lines that hold content (not blank, not only a comment), each with its number and indentation.
    private static List<ContentLine> ContentLines(string text)
    {
        var lines = new List<ContentLine>();
        string[] raw = text.Split('\n');
        for (int index = 0; index < raw.Length; index++)
        {
            string line = raw[index].TrimEnd('\r');
            string content = line.TrimStart(' ', '\t');
            if (content.Length == 0 || content[0] == '#')
            {
                continue;
            }

            int number = index + 1;
            int indent = line.Length - line.TrimStart(' ').Length;
            if (line[indent] == '\t')
            {
                throw new YamlException(number, "A tab cannot indent a line; indent with spaces.");
            }

            string? marker = indent == 0 ? YamlScalars.DocumentMarkerProblem(line) : null;
            if (marker is not null)
            {
                throw new YamlException(number, LineMessage.Sentence(marker));
            }

            lines.Add(new ContentLine(number, indent, line));
        }

        return lines;
    }

    // One line with content: its 1-based number, the column its content starts at, and its text.
    private readonly record struct ContentLine(int Number, int Indent, string Text)
    {
        // Whether the line is a list item: '-' then white space or the end of the line.
        internal bool IsItem => Text[Indent] == '-' && YamlScalars.EndsWord(Text, Indent + 1);
    }

    // Reads the block structure line by line. A node starts on the current line; the indentation of that line is the
    // node's own, and every line of a block lines up with it.
    private sealed class BlockReader
    {
        private readonly List<ContentLine> _lines;
        private int _next;

        internal BlockReader(List<ContentLine> lines) => _lines = lines;

        private ContentLine? Current => _next < _lines.Count ? _lines[_next] : null;

        internal YamlNode Document()
        {
            ContentLine first = Current ?? throw new YamlException(1, "The document is empty.");
            YamlNode root = Node(first.Indent);
            return Current is { } extra ? throw Misaligned(extra) : root;
        }

        private static YamlException Problem(int line, string problem) =>
            new(line, LineMessage.Sentence(problem));

        private static YamlException Misaligned(ContentLine line) =>
            new(line.Number, "This line does not line up with the lines it belongs with.");

        // Finds the key a line starts with at its indentation: a plain or quoted key, then ':' and white space or the
        // end of the line. Returns false when the line holds no key there (a list item, a flow node or a scalar).
        private static bool KeyAt(ContentLine line, out string key, out bool isQuoted, out int valueStart)
        {
            string text = line.Text;
            int position = line.Indent;
            key = string.Empty;
            valueStart = 0;
            isQuoted = text[position] is '"' or '\'';
            if (isQuoted)
            {
                if (YamlScalars.QuotedScalarProblem(text, position, out key, out int after) is not null)
                {
                    return false;
                }

                int colon = YamlScalars.SkipSpaces(text, after);
                valueStart = colon + 1;
                return colon < text.Length && text[colon] == ':' && YamlScalars.EndsWord(text, colon + 1);
            }

            if (text[position] is '{' or '[' || line.IsItem)
            {
                return false;
            }

            int comment = YamlScalars.CommentStart(text, position + 1);
            int end = comment < 0 ? text.Length : comment;
            for (int index = position; index < end; index++)
            {
                if (text[index] == ':' && YamlScalars.EndsWord(text, index + 1))
                {
                    key = text[position..index].TrimEnd(' ', '\t');
                    valueStart = index + 1;
                    return true;
                }
            }

            return false;
        }

        // A value that starts and ends on its line: a flow node, a quoted scalar or a plain scalar.
        private static YamlNode Inline(ContentLine line, int position)
        {
            string text = line.Text;
            if (text[position] is '{' or '[')
            {
                YamlNode node = YamlFlowReader.Read(text, position, line.Number, out int next);
                string? after = YamlScalars.TrailingCommentProblem(text, next, "bracket");
                return after is null ? node : throw Problem(line.Number, after);
            }

            if (text[position] is '"' or '\'')
            {
                string? quoted = YamlScalars.QuotedScalarProblem(text, position, out string value, out int next)
                    ?? YamlScalars.TrailingCommentProblem(text, next, "quote");
                return quoted is null ? new YamlScalar(line.Number, value, IsQuoted: true) : throw Problem(line.Number, quoted);
            }

            if (text[position] == '-' && YamlScalars.EndsWord(text, position + 1))
            {
                throw new YamlException(line.Number, "A list cannot start on its key's line; put each item on its own line.");
            }

            string rest = text[position..];
            string scalar = string.Empty;
            string? plain = YamlScalars.ReservedIndicatorProblem(rest);
            plain ??= YamlScalars.PlainScalarProblem(rest, out scalar);
            return plain is null ? new YamlScalar(line.Number, scalar, IsQuoted: false) : throw Problem(line.Number, plain);
        }

        // The node that starts on the current line, whose indentation is the given one.
        private YamlNode Node(int indent)
        {
            ContentLine line = _lines[_next];
            if (line.IsItem)
            {
                return Sequence(indent);
            }

            if (KeyAt(line, out _, out _, out _))
            {
                return Mapping(indent);
            }

            _next++;
            return Inline(line, indent);
        }

        private YamlMapping Mapping(int indent)
        {
            var entries = new List<YamlEntry>();
            var keys = new MappingKeys();
            int start = _lines[_next].Number;
            while (Current is { } line && line.Indent == indent)
            {
                if (!KeyAt(line, out string key, out bool isQuoted, out int valueStart))
                {
                    string expected = line.IsItem
                        ? "A list item cannot sit among the keys of a mapping; put the list under a key that ends in ':'."
                        : "Expected 'key: value' here, like the lines above it.";
                    throw new YamlException(line.Number, expected);
                }

                keys.Add(key, isQuoted, line.Number);
                _next++;
                entries.Add(new YamlEntry(line.Number, key, Value(line, valueStart, indent)));
            }

            EndBlock(indent);
            return new YamlMapping(start, entries);
        }

        private YamlSequence Sequence(int indent)
        {
            var items = new List<YamlNode>();
            int start = _lines[_next].Number;
            while (Current is { IsItem: true } line && line.Indent == indent)
            {
                int content = YamlScalars.SkipSpaces(line.Text, indent + 1);
                if (content == line.Text.Length || line.Text[content] == '#')
                {
                    _next++;
                    items.Add(Current is { } child && child.Indent > indent ? Node(child.Indent) : new YamlEmpty(line.Number));
                    continue;
                }

                // The item's content starts on the dash's line: read it as a block whose indentation is its column, so
                // the lines that continue it (a mapping's next keys) line up with its first key.
                _lines[_next] = line with { Indent = content, Text = string.Concat(new string(' ', content), line.Text.AsSpan(content)) };
                items.Add(Node(content));
            }

            EndBlock(indent);
            return new YamlSequence(start, items);
        }

        // The value after a key: on the key's line, or the block below it (indented further, or a list at the key's own
        // indentation), or empty.
        private YamlNode Value(ContentLine line, int valueStart, int indent)
        {
            int position = YamlScalars.SkipSpaces(line.Text, valueStart);
            if (position < line.Text.Length && line.Text[position] != '#')
            {
                return Inline(line, position);
            }

            return Current switch
            {
                { } child when child.Indent > indent => Node(child.Indent),
                { IsItem: true } item when item.Indent == indent => Sequence(indent),
                _ => new YamlEmpty(line.Number),
            };
        }

        // A block ends at a line indented less than it; a line indented more, that no node took, is misaligned.
        private void EndBlock(int indent)
        {
            if (Current is { } line && line.Indent > indent)
            {
                throw Misaligned(line);
            }
        }
    }
}
