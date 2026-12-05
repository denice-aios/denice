// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Yaml;

/// <summary>
/// Reads one flow node, <c>{ card: os }</c> or <c>[ a, b ]</c>, nested as deep as written, on one line: Denice's
/// strict YAML keeps a flow node on the line it starts on.
/// </summary>
internal sealed class YamlFlowReader
{
    private readonly string _text;
    private readonly int _line;
    private int _position;

    private YamlFlowReader(string text, int position, int line)
    {
        _text = text;
        _position = position;
        _line = line;
    }

    private bool AtEnd => _position >= _text.Length;

    /// <summary>Reads the flow node that starts at a position of a line.</summary>
    /// <param name="text">The line.</param>
    /// <param name="position">The position of the node's <c>{</c> or <c>[</c>.</param>
    /// <param name="line">The 1-based line.</param>
    /// <param name="next">The position just after the node's closing bracket.</param>
    /// <returns>The node.</returns>
    /// <exception cref="YamlException">The node is not strict YAML or does not close on the line.</exception>
    internal static YamlNode Read(string text, int position, int line, out int next)
    {
        var reader = new YamlFlowReader(text, position, line);
        YamlNode node = reader.Node();
        next = reader._position;
        return node;
    }

    private static char Opening(char close) => close == '}' ? '{' : '[';

    private YamlNode Node()
    {
        _position = YamlScalars.SkipSpaces(_text, _position);
        if (AtEnd)
        {
            throw new YamlException(_line, "A value is missing.");
        }

        return _text[_position] switch
        {
            '{' => Mapping(),
            '[' => Sequence(),
            '"' or '\'' => Quoted(),
            _ => Plain(),
        };
    }

    private YamlMapping Mapping()
    {
        var entries = new List<YamlEntry>();
        var keys = new MappingKeys();
        Items('}', () =>
        {
            bool isQuoted = _text[_position] is '"' or '\'';
            string key = isQuoted ? Quoted().Text : PlainKey();
            keys.Add(key, isQuoted, _line);
            if (AtEnd || _text[_position] != ':' || !EndsFlowWord(_position + 1))
            {
                throw new YamlException(_line, $"Expected ':' after the key “{key}”.");
            }

            _position = YamlScalars.SkipSpaces(_text, _position + 1);
            YamlNode value = AtEnd || _text[_position] is ',' or '}' ? new YamlEmpty(_line) : Node();
            entries.Add(new YamlEntry(_line, key, value));
        });
        return new YamlMapping(_line, entries);
    }

    private YamlSequence Sequence()
    {
        var items = new List<YamlNode>();
        Items(']', () => items.Add(Node()));
        return new YamlSequence(_line, items);
    }

    // The items between an opening bracket (at the position) and its close, separated by commas; a comma may follow the
    // last item. Each item is read by readItem from its first character.
    private void Items(char close, Action readItem)
    {
        _position++;
        while (true)
        {
            SkipToContent(close);
            if (_text[_position] == close)
            {
                _position++;
                return;
            }

            readItem();
            SkipToContent(close);
            if (_text[_position] == ',')
            {
                _position++;
            }
            else if (_text[_position] != close)
            {
                throw new YamlException(_line, $"Expected ',' or '{close}' after a value, not '{_text[_position]}'.");
            }
        }
    }

    // Moves past white space to the next character of the flow node; the line ending first, or a comment (which runs to
    // the end of the line), leaves the node unclosed.
    private void SkipToContent(char close)
    {
        _position = YamlScalars.SkipSpaces(_text, _position);
        if (AtEnd || (_text[_position] == '#' && YamlScalars.IsSpace(_text[_position - 1])))
        {
            throw new YamlException(_line, $"The '{Opening(close)}' is not closed on this line; flow {{ }} and [ ] stay on one line.");
        }
    }

    private YamlScalar Quoted()
    {
        string? problem = YamlScalars.QuotedScalarProblem(_text, _position, out string value, out _position);
        return problem is null ? new YamlScalar(_line, value, IsQuoted: true) : throw new YamlException(_line, LineMessage.Sentence(problem));
    }

    private YamlScalar Plain()
    {
        int start = _position;
        while (!AtEnd && !EndsPlain(_position) && !(_text[_position] == ':' && EndsFlowWord(_position + 1)))
        {
            _position++;
        }

        string plain = _text[start.._position].TrimEnd(' ', '\t');
        if (plain.Length == 0)
        {
            throw new YamlException(_line, "A value is missing.");
        }

        if (plain[0] == '-' && YamlScalars.EndsWord(plain, 1))
        {
            throw new YamlException(_line, "A list item ('- ') cannot be inside { } or [ ]; separate the items with commas.");
        }

        string? indicator = YamlScalars.ReservedIndicatorProblem(plain);
        return indicator is null ? new YamlScalar(_line, plain, IsQuoted: false) : throw new YamlException(_line, LineMessage.Sentence(indicator));
    }

    // A plain key runs to its ':'; a flow indicator before it means the key is missing its ':'.
    private string PlainKey()
    {
        int start = _position;
        while (!AtEnd && !EndsPlain(_position) && _text[_position] != ':')
        {
            _position++;
        }

        return _text[start.._position].TrimEnd(' ', '\t');
    }

    // Whether a plain scalar in a flow node ends before this position: at a flow indicator or a comment.
    private bool EndsPlain(int position) =>
        _text[position] is ',' or '[' or ']' or '{' or '}' || (_text[position] == '#' && YamlScalars.IsSpace(_text[position - 1]));

    // Whether a ':' just before this position separates a key from its value: white space, a flow indicator or the end
    // of the line follows it.
    private bool EndsFlowWord(int position) =>
        position >= _text.Length || YamlScalars.IsSpace(_text[position]) || _text[position] is ',' or '}' or ']';
}
