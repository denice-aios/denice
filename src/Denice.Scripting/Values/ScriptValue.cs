// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace Denice.Scripting.Values;

/// <summary>
/// One value while a script runs: a literal, a fact, or a for-each item. Immutable. Its static operations are the ones
/// the script's expression tree calls (compare, read as true or false, list the items, read a member); each one that
/// cannot go on fails its step with a <see cref="ScriptStepException"/> that says why.
/// </summary>
public sealed class ScriptValue
{
    private ScriptValue(ScriptValueKind kind) => Kind = kind;

    /// <summary>Gets what the value is.</summary>
    public ScriptValueKind Kind { get; }

    /// <summary>Gets a record's members by name, for an action's reader of a structured argument; none for any other value.</summary>
    internal IEnumerable<KeyValuePair<string, ScriptValue>> Members => MemberParts;

    private string TextPart { get; init; } = string.Empty;

    private decimal NumberPart { get; init; }

    private bool TruthPart { get; init; }

    private ImmutableArray<ScriptValue> ItemParts { get; init; } = [];

    private ImmutableSortedDictionary<string, ScriptValue> MemberParts { get; init; } =
        ImmutableSortedDictionary<string, ScriptValue>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>Makes a text value.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The value.</returns>
    public static ScriptValue Text(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new ScriptValue(ScriptValueKind.Text) { TextPart = text };
    }

    /// <summary>Makes a number value.</summary>
    /// <param name="number">The number.</param>
    /// <returns>The value.</returns>
    public static ScriptValue Number(decimal number) => new(ScriptValueKind.Number) { NumberPart = number };

    /// <summary>Makes a <c>true</c> or <c>false</c> value.</summary>
    /// <param name="truth">The truth.</param>
    /// <returns>The value.</returns>
    public static ScriptValue Truth(bool truth) => new(ScriptValueKind.Truth) { TruthPart = truth };

    /// <summary>Makes a list value.</summary>
    /// <param name="items">The items in order.</param>
    /// <returns>The value.</returns>
    public static ScriptValue List(IEnumerable<ScriptValue> items) => new(ScriptValueKind.List) { ItemParts = [.. items] };

    /// <summary>Makes a record of named values.</summary>
    /// <param name="members">The members, each name once.</param>
    /// <returns>The value.</returns>
    public static ScriptValue Record(IEnumerable<KeyValuePair<string, ScriptValue>> members) =>
        new(ScriptValueKind.Record) { MemberParts = ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal, members) };

    /// <summary>
    /// Gets a value indicating whether two values are the same: the same kind and the same contents (<c>equal</c>, and
    /// a switch case's match).
    /// </summary>
    /// <param name="left">One value.</param>
    /// <param name="right">The other value.</param>
    /// <returns><see langword="true"/> when they are the same.</returns>
    public static bool Same(ScriptValue left, ScriptValue right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return left.Kind == right.Kind && left.Kind switch
        {
            ScriptValueKind.Text => string.Equals(left.TextPart, right.TextPart, StringComparison.Ordinal),
            ScriptValueKind.Number => left.NumberPart == right.NumberPart,
            ScriptValueKind.Truth => left.TruthPart == right.TruthPart,
            ScriptValueKind.List => left.ItemParts.Length == right.ItemParts.Length && left.ItemParts.Zip(right.ItemParts).All(pair => Same(pair.First, pair.Second)),
            _ => left.MemberParts.Count == right.MemberParts.Count
                && left.MemberParts.All(member => right.MemberParts.TryGetValue(member.Key, out ScriptValue? other) && Same(member.Value, other)),
        };
    }

    /// <summary>Gets a value indicating whether one value is less than another (<c>less</c>): two numbers or two texts.</summary>
    /// <param name="left">The value on the left.</param>
    /// <param name="right">The value on the right.</param>
    /// <returns><see langword="true"/> when the left is less.</returns>
    /// <exception cref="ScriptStepException">The values are not two numbers or two texts.</exception>
    public static bool Less(ScriptValue left, ScriptValue right) => Order(left, right, "less") < 0;

    /// <summary>
    /// Gets a value indicating whether one value is greater than another (<c>greater</c>): two numbers or two texts.
    /// </summary>
    /// <param name="left">The value on the left.</param>
    /// <param name="right">The value on the right.</param>
    /// <returns><see langword="true"/> when the left is greater.</returns>
    /// <exception cref="ScriptStepException">The values are not two numbers or two texts.</exception>
    public static bool Greater(ScriptValue left, ScriptValue right) => Order(left, right, "greater") > 0;

    /// <summary>Reads a value where the script needs <c>true</c> or <c>false</c>, such as an if's test.</summary>
    /// <param name="value">The value.</param>
    /// <param name="part">The part that needs it, named in the reason.</param>
    /// <returns>The truth.</returns>
    /// <exception cref="ScriptStepException">The value is not true or false.</exception>
    public static bool IsTrue(ScriptValue value, string part)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Kind == ScriptValueKind.Truth
            ? value.TruthPart
            : throw new ScriptStepException($"{part} must be true or false, not {value.Describe()}.");
    }

    /// <summary>Reads a value where the script needs a list, such as a for-each's <c>in</c>.</summary>
    /// <param name="value">The value.</param>
    /// <param name="part">The part that needs it, named in the reason.</param>
    /// <returns>The items in order.</returns>
    /// <exception cref="ScriptStepException">The value is not a list.</exception>
    public static ScriptValue[] ItemsOf(ScriptValue value, string part)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Kind == ScriptValueKind.List
            ? [.. value.ItemParts]
            : throw new ScriptStepException($"{part} needs a list, not {value.Describe()}.");
    }

    /// <summary>Reads one member of a record, such as <c>software</c> of <c>{ var: gpu.software }</c>.</summary>
    /// <param name="value">The record.</param>
    /// <param name="member">The member's name.</param>
    /// <param name="path">What the record is called in the script, such as <c>gpu</c>, named in the reason.</param>
    /// <returns>The member's value.</returns>
    /// <exception cref="ScriptStepException">The value is not a record, or has no such member.</exception>
    public static ScriptValue MemberOf(ScriptValue value, string member, string path)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(member);
        if (value.Kind != ScriptValueKind.Record)
        {
            throw new ScriptStepException($"{path} is {value.Describe()}, which has no {member}.");
        }

        return value.MemberParts.TryGetValue(member, out ScriptValue? found)
            ? found
            : throw new ScriptStepException($"{path} has no {member}.");
    }

    /// <summary>
    /// Describes the value for a reason, a value bare as the script writes it: <c>macos</c>, <c>4</c>, <c>true</c>,
    /// <c>a list</c>, <c>a record</c>. Tim's rule for every script error message: values bare, no quotes.
    /// </summary>
    /// <returns>The description.</returns>
    public string Describe() => Kind switch
    {
        ScriptValueKind.List => "a list",
        ScriptValueKind.Record => "a record",
        _ => ToString(),
    };

    /// <summary>Writes the value as a script would: <c>macos</c>, <c>4</c>, <c>true</c>, <c>[ a, b ]</c>, <c>{ a: 1 }</c>.</summary>
    /// <returns>The text.</returns>
    public override string ToString() => Kind switch
    {
        ScriptValueKind.Text => TextPart,
        ScriptValueKind.Number => NumberPart.ToString(CultureInfo.InvariantCulture),
        ScriptValueKind.Truth => TruthPart ? "true" : "false",
        ScriptValueKind.List => $"[ {string.Join(", ", ItemParts)} ]",
        _ => $"{{ {string.Join(", ", MemberParts.Select(member => $"{member.Key}: {member.Value}"))} }}",
    };

    private static int Order(ScriptValue left, ScriptValue right, string comparison)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return (left.Kind, right.Kind) switch
        {
            (ScriptValueKind.Number, ScriptValueKind.Number) => left.NumberPart.CompareTo(right.NumberPart),
            (ScriptValueKind.Text, ScriptValueKind.Text) => string.CompareOrdinal(left.TextPart, right.TextPart),
            _ => throw new ScriptStepException(
                $"{comparison} compares two numbers or two texts, not {left.Describe()} and {right.Describe()}."),
        };
    }
}
