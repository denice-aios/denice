// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Scripting.Values;
using Denice.Yaml;

namespace Denice.Scripting.Script;

/// <summary>
/// Gate 2 (Shape) for values: a value is a literal, or a one-key mapping that is <c>fact</c>, <c>var</c>,
/// <c>equal</c>, <c>less</c>, <c>greater</c>, <c>and</c>, <c>or</c> or <c>not</c>. One key per value, as in JsonLogic
/// ("There is only one key per JsonLogic rule.").
/// </summary>
internal static class ValueShape
{
    private static readonly string[] Operations = ["fact", "var", "equal", "less", "greater", "and", "or", "not"];

    /// <summary>Reads the value of a field.</summary>
    /// <param name="field">The field, such as <c>test:</c>.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptException">The field has no value, or it is not a value.</exception>
    internal static ScriptExpression Of(YamlEntry field) =>
        field.Value is YamlEmpty ? throw ScriptFields.Shape(field.Line, $"{field.Key} needs a value.") : Of(field.Value);

    /// <summary>Reads a literal: quoted is text; plain <c>true</c> and <c>false</c> are true or false; plain digits are a number.</summary>
    /// <param name="scalar">The scalar.</param>
    /// <returns>The literal.</returns>
    /// <exception cref="ScriptException">The scalar is plain <c>null</c> or <c>~</c>: a script has no empty value.</exception>
    internal static LiteralExpression Literal(YamlScalar scalar)
    {
        string text = scalar.Text;
        if (scalar.IsQuoted)
        {
            return new LiteralExpression(scalar.Line, ScriptValue.Text(text));
        }

        if (scalar.Value is null)
        {
            throw ScriptFields.Shape(scalar.Line, $"A script has no empty value; write \"{text}\" in quotes to mean the text.");
        }

        ScriptValue value = text switch
        {
            "true" => ScriptValue.Truth(true),
            "false" => ScriptValue.Truth(false),
            _ when IsNumber(text) => ScriptValue.Number(decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)),
            _ => ScriptValue.Text(text),
        };
        return new LiteralExpression(scalar.Line, value);
    }

    /// <summary>Gets a value indicating whether text is a name: a letter, then letters, digits, '-' or '_'.</summary>
    /// <param name="text">The text.</param>
    /// <returns><see langword="true"/> for a name.</returns>
    internal static bool IsName(string text) =>
        text.Length > 0 && char.IsAsciiLetter(text[0]) && text.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    // A number is written plain: an optional '-', digits, and an optional '.' with digits.
    private static bool IsNumber(string text)
    {
        string digits = text.StartsWith('-') ? text[1..] : text;
        int point = digits.IndexOf('.', StringComparison.Ordinal);
        string whole = point < 0 ? digits : digits[..point];
        string fraction = point < 0 ? "0" : digits[(point + 1)..];
        return whole.Length > 0 && fraction.Length > 0 && whole.All(char.IsAsciiDigit) && fraction.All(char.IsAsciiDigit);
    }

    private static ScriptExpression Of(YamlNode node)
    {
        if (node is YamlScalar scalar)
        {
            return Literal(scalar);
        }

        if (node is not YamlMapping { Entries: [YamlEntry operation] } || !Operations.Contains(operation.Key, StringComparer.Ordinal))
        {
            throw ScriptFields.Shape(node.Line, $"A value is a literal, or one of {Words.Or(Operations)}, like {{ fact: os.type }}.");
        }

        return operation.Key switch
        {
            "fact" => Fact(operation),
            "var" => Var(operation),
            "equal" => Compare(operation, CompareKind.Equal),
            "less" => Compare(operation, CompareKind.Less),
            "greater" => Compare(operation, CompareKind.Greater),
            "and" => Logic(operation, LogicKind.And),
            "or" => Logic(operation, LogicKind.Or),
            _ => new LogicExpression(operation.Line, LogicKind.Not, [Of(operation)]),
        };
    }

    private static FactExpression Fact(YamlEntry operation) =>
        operation.Value is YamlScalar { IsQuoted: false } name && name.Text.Split('.').All(IsName)
            ? new FactExpression(operation.Line, name.Text)
            : throw ScriptFields.Shape(operation.Line, "fact names a fact, like { fact: os.type }.");

    private static VarExpression Var(YamlEntry operation)
    {
        string[] path = operation.Value is YamlScalar { IsQuoted: false } name ? name.Text.Split('.') : [];
        return path.Length > 0 && path.All(IsName)
            ? new VarExpression(operation.Line, path[0], path[1..])
            : throw ScriptFields.Shape(operation.Line, "var names a variable, like { var: gpu } or { var: gpu.software }.");
    }

    private static CompareExpression Compare(YamlEntry operation, CompareKind kind)
    {
        IReadOnlyList<ScriptExpression> operands = Operands(operation);
        return operands.Count == 2
            ? new CompareExpression(operation.Line, kind, operands[0], operands[1])
            : throw ScriptFields.Shape(operation.Line, $"{operation.Key} compares two values, like {{ {operation.Key}: [ a, b ] }}.");
    }

    private static LogicExpression Logic(YamlEntry operation, LogicKind kind)
    {
        IReadOnlyList<ScriptExpression> operands = Operands(operation);
        return operands.Count >= 2
            ? new LogicExpression(operation.Line, kind, operands)
            : throw ScriptFields.Shape(operation.Line, $"{operation.Key} needs two or more values, like {{ {operation.Key}: [ a, b ] }}.");
    }

    // The values of an operation that takes a list; an empty list when it was not given one.
    private static IReadOnlyList<ScriptExpression> Operands(YamlEntry operation) =>
        operation.Value is YamlSequence list ? [.. list.Items.Select(Of)] : [];
}
