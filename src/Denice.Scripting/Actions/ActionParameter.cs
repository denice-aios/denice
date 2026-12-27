// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Script;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// One parameter of an action: its name, the values it accepts, and the C# type the action takes it as. Gate 3 checks a
/// script's argument against it: <c>Line 5: parameter card: is os, cpu or message, not gpu.</c>. A parameter is one of a
/// closed set of words, a number of seconds, a text, or a list or record an action's own typed reader reads
/// (<see cref="Read{T}"/>); a parameter that goes only with one word of another parameter (the message of
/// <c>card: message</c>) is needed with that word and refused without it; a parameter that may be left out
/// (<see cref="Optional"/>) takes its fallback when it is. Its messages name it, or the part of it refused, as
/// <c>parameter &lt;path&gt;:</c> and a refused value bare, as the script wrote it.
/// </summary>
internal sealed class ActionParameter
{
    // The highest frequency a 48 kHz audio context can play is below half its rate.
    private const int Nyquist = 24000;

    // The longest duration a number of seconds may give: a TimeSpan's whole range, in seconds.
    private static readonly decimal MostSeconds = (decimal)TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond;

    private readonly Func<ArgumentLiteral, object> _read;

    private ActionParameter(string name, Type type, Func<ArgumentLiteral, object> read, ParameterCondition? condition)
    {
        Name = name;
        Type = type;
        _read = read;
        Condition = condition;
    }

    // A parameter of one literal: the value it is converted to, or null and the refusal of what it is not.
    private ActionParameter(string name, Type type, Func<ScriptValue, object?> convert, Func<ScriptValue, string> refusal, ParameterCondition? condition)
        : this(name, type, literal => convert(literal.Value) ?? throw literal.Refusal(refusal(literal.Value)), condition)
    {
    }

    private ActionParameter(ActionParameter parameter, object? fallback, string? apartFrom)
        : this(parameter.Name, parameter.Type, parameter._read, parameter.Condition)
    {
        CanLeaveOut = true;
        Fallback = fallback;
        ApartFrom = apartFrom;
    }

    // A parameter named only to refuse: never read, for a call that gives it is refused before its value is.
    private ActionParameter(string name, RefusedParameter refused)
        : this(name, typeof(void), _ => throw new InvalidOperationException($"parameter {name}: is refused, never read."), condition: null)
    {
        CanLeaveOut = true;
        RefusedBy = refused;
    }

    /// <summary>Gets the parameter's name, as the script writes it under <c>with</c>.</summary>
    internal string Name { get; }

    /// <summary>Gets the C# type the action takes the parameter as.</summary>
    internal Type Type { get; }

    /// <summary>
    /// Gets the word of another parameter this one goes only with, or <see langword="null"/> when the parameter is always
    /// needed.
    /// </summary>
    internal ParameterCondition? Condition { get; }

    /// <summary>Gets a value indicating whether a call may leave the parameter out, which then takes <see cref="Fallback"/>.</summary>
    internal bool CanLeaveOut { get; }

    /// <summary>Gets the value the action is called with when a call leaves the parameter out.</summary>
    internal object? Fallback { get; }

    /// <summary>
    /// Gets the name of another parameter a call may not give with this one (<c>gradient:</c> apart from <c>colour:</c>), or
    /// <see langword="null"/> when it goes with any.
    /// </summary>
    internal string? ApartFrom { get; }

    /// <summary>
    /// Gets what refuses the parameter whenever a call gives it (<see cref="Refusing"/>), or <see langword="null"/> for a
    /// parameter the action takes. A refused parameter is never passed to the action's method.
    /// </summary>
    internal RefusedParameter? RefusedBy { get; }

    /// <summary>Gets the parameter as a message names it: <c>parameter card:</c>.</summary>
    internal string Called => $"parameter {Key}";

    /// <summary>Gets the parameter's name as the script writes it before its value: <c>card:</c>.</summary>
    internal string Key => $"{Name}:";

    /// <summary>Makes a parameter that accepts one of a closed set of words.</summary>
    /// <typeparam name="T">The C# type the action takes it as.</typeparam>
    /// <param name="name">The parameter's name.</param>
    /// <param name="choices">Each word and its value, in the order a message lists them.</param>
    /// <returns>The parameter.</returns>
    internal static ActionParameter Choice<T>(string name, params (string Word, T Value)[] choices)
        where T : notnull
    {
        ActionChoice[] words = [.. choices.Select(choice => new ActionChoice(choice.Word, choice.Value))];
        return new(
            name,
            typeof(T),
            value => value.Kind == ScriptValueKind.Text
                ? words.FirstOrDefault(item => string.Equals(item.Word, value.ToString(), StringComparison.Ordinal))?.Value
                : null,
            Refused(Words.Or([.. words.Select(item => item.Word)])),
            condition: null);
    }

    /// <summary>
    /// Makes a parameter that accepts a number of seconds greater than zero, such as <c>3</c> or <c>0.1</c>, that is a
    /// duration: at least one tick, and no longer than a duration can be.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="TimeSpan"/>.</returns>
    internal static ActionParameter Seconds(string name) => new(
        name,
        typeof(TimeSpan),
        value => value.Kind == ScriptValueKind.Number && decimal.Parse(value.ToString(), CultureInfo.InvariantCulture) is var seconds
            && seconds > 0 && seconds <= MostSeconds && (long)(seconds * TimeSpan.TicksPerSecond) is > 0 and var ticks
                ? TimeSpan.FromTicks(ticks)
                : null,
        value => value.Kind == ScriptValueKind.Number && decimal.Parse(value.ToString(), CultureInfo.InvariantCulture) > MostSeconds
            ? string.Create(CultureInfo.InvariantCulture, $"is at most {MostSeconds:0} seconds, not {value.Describe()}")
            : Refused("a number greater than 0")(value),
        condition: null);

    /// <summary>
    /// Makes a parameter that accepts a number of seconds of zero or more, such as an offset <c>0</c> or <c>2.5</c>, that is
    /// a duration no longer than a duration can be.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="TimeSpan"/>.</returns>
    internal static ActionParameter Offset(string name) => new(
        name,
        typeof(TimeSpan),
        value => Number(value) is { } seconds && seconds >= 0 && seconds <= MostSeconds
            ? TimeSpan.FromTicks((long)(seconds * TimeSpan.TicksPerSecond))
            : null,
        value => Number(value) > MostSeconds
            ? string.Create(CultureInfo.InvariantCulture, $"is at most {MostSeconds:0} seconds, not {value.Describe()}")
            : Refused("a number of 0 or more")(value),
        condition: null);

    /// <summary>Makes a parameter that accepts an amplitude: a number greater than 0 and at most 1.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="double"/>.</returns>
    internal static ActionParameter Level(string name) => new(
        name,
        typeof(double),
        value => Number(value) is { } level && level > 0 && level <= 1 ? (double)level : null,
        Refused("a number greater than 0 and at most 1"),
        condition: null);

    /// <summary>
    /// Makes a parameter that accepts a frequency in hertz a 48 kHz audio context can play: greater than 0 and below its
    /// Nyquist limit, 24000.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="double"/>.</returns>
    internal static ActionParameter Hertz(string name) => new(
        name,
        typeof(double),
        value => Number(value) is { } hertz && hertz > 0 && hertz < Nyquist ? (double)hertz : null,
        Refused(string.Create(CultureInfo.InvariantCulture, $"a number greater than 0 and below {Nyquist}")),
        condition: null);

    /// <summary>Makes a parameter that accepts <c>true</c> or <c>false</c>.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="bool"/>.</returns>
    internal static ActionParameter Truth(string name) => new(
        name,
        typeof(bool),
        value => value.Kind == ScriptValueKind.Truth ? ScriptValue.IsTrue(value, name) : null,
        Refused("true or false"),
        condition: null);

    /// <summary>Makes a parameter that accepts a text that is not empty.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="string"/>.</returns>
    internal static ActionParameter Text(string name) => new(name, typeof(string), NotEmpty, TextRefusal, condition: null);

    /// <summary>Makes a parameter that accepts a text that is not empty, needed only with one word of another parameter.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <param name="condition">The word of another parameter this one goes only with.</param>
    /// <returns>The parameter, taken as a <see cref="string"/>.</returns>
    internal static ActionParameter Text(string name, ParameterCondition condition) => new(name, typeof(string), NotEmpty, TextRefusal, condition);

    /// <summary>
    /// Makes a parameter that accepts a plain name: one or more letters, digits, <c>-</c> and <c>.</c>, such as
    /// <c>first-measured</c> or <c>first-measured.started</c>, so a run-output line can print it as it is, with no quoting.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="string"/>.</returns>
    internal static ActionParameter Plain(string name) => new(
        name,
        typeof(string),
        value => NotEmpty(value) is { } text && text.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.') ? text : null,
        PlainRefusal,
        condition: null);

    /// <summary>
    /// Makes a parameter whose literal (a scalar, list or record) the action's own typed reader reads, refusing what it does
    /// not accept with the literal's path and line (<see cref="ArgumentLiteral"/>).
    /// </summary>
    /// <typeparam name="T">The C# type the action takes it as.</typeparam>
    /// <param name="name">The parameter's name.</param>
    /// <param name="read">The reader: the value, or a <see cref="ScriptException"/> from the literal it refuses.</param>
    /// <returns>The parameter.</returns>
    internal static ActionParameter Read<T>(string name, Func<ArgumentLiteral, T> read)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(read);
        return new(name, typeof(T), literal => read(literal), condition: null);
    }

    /// <summary>Makes a parameter that accepts the name of one of the orb's cameras (<see cref="IOrbCameras"/>), such as <c>main</c>.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as an <see cref="OrbCamera"/>.</returns>
    internal static ActionParameter Camera(string name) => new(
        name,
        typeof(OrbCamera),
        value => value.Kind == ScriptValueKind.Text
            ? ServiceLookup.Get<IOrbCameras>().Cameras.FirstOrDefault(camera => string.Equals(camera.Name, value.ToString(), StringComparison.Ordinal))
            : null,
        value => Refused(Words.Or([.. ServiceLookup.Get<IOrbCameras>().Cameras.Select(camera => camera.Name)]))(value),
        condition: null);

    /// <summary>
    /// Makes a parameter that accepts a zoom as a percentage of the original size greater than 0, such as <c>200%</c>
    /// (2:1) or <c>100%</c> (today's size).
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="double"/> share: 2 for <c>200%</c>.</returns>
    internal static ActionParameter Zoom(string name) => new(
        name,
        typeof(double),
        value => value.Kind == ScriptValueKind.Text ? OrbCameraZoom.Share(value.ToString()) : null,
        Refused("a percentage greater than 0 like 200%"),
        condition: null);

    /// <summary>
    /// Makes a parameter an action names only to refuse: a call that gives it is refused at the Meaning gate with the reason
    /// the value of another parameter gives, as <c>move:</c> of <c>orb.camera</c> is refused by its locked camera.
    /// </summary>
    /// <param name="name">The parameter's name.</param>
    /// <param name="by">The parameter whose value gives the reason; one the action takes.</param>
    /// <param name="reason">The reason for that parameter's value.</param>
    /// <returns>The parameter, which a call may leave out.</returns>
    internal static ActionParameter Refusing(string name, ActionParameter by, Func<object?, string> reason)
    {
        ArgumentNullException.ThrowIfNull(by);
        return new(name, new RefusedParameter(by.Name, reason));
    }

    /// <summary>Makes a parameter that accepts a colour as <c>"#rrggbb"</c>.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as an <see cref="OrbSolidColour"/>.</returns>
    internal static ActionParameter Colour(string name) =>
        new(name, typeof(OrbSolidColour), value => value.Kind == ScriptValueKind.Text ? ParseColour(value.ToString()) : null, Refused("a colour like \"#6080ff\""), condition: null);

    /// <summary>Makes a parameter that accepts a two-colour gradient from left to right, as <c>[ "#rrggbb", "#rrggbb" ]</c>.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as an <see cref="OrbGradient"/>.</returns>
    internal static ActionParameter Gradient(string name) => new(
        name,
        typeof(OrbGradient),
        value => value.Kind == ScriptValueKind.List && ScriptValue.ItemsOf(value, name) is [{ Kind: ScriptValueKind.Text } left, { Kind: ScriptValueKind.Text } right]
            && ParseColour(left.ToString()) is { } from && ParseColour(right.ToString()) is { } to
                ? new OrbGradient(from, to)
                : null,
        Refused("two colours like [ \"#6080ff\", \"#28e0cc\" ]"),
        condition: null);

    /// <summary>Gets this parameter as one a call may leave out, which then takes the fallback.</summary>
    /// <param name="fallback">The value the action is called with when the call leaves the parameter out.</param>
    /// <returns>The parameter.</returns>
    internal ActionParameter Optional(object? fallback) => new(this, fallback, ApartFrom);

    /// <summary>Gets this parameter, which a call may leave out, as one a call may not give with another.</summary>
    /// <param name="other">The other parameter.</param>
    /// <returns>The parameter.</returns>
    internal ActionParameter Apart(ActionParameter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new(this, Fallback, other.Name);
    }

    /// <summary>Turns a script's argument into the value the action is called with.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptException">The argument, or a part of it, is not a value the parameter accepts (gate 3).</exception>
    internal object Convert(CallArgument argument) => ValueOf(ArgumentLiteral.Of(argument));

    /// <summary>
    /// Reads a literal, or a part of one, as this parameter reads its argument: the same values accepted and the same
    /// refusals, named by the literal's own path (a field of a record in a list reads as its top-level kin does).
    /// </summary>
    /// <param name="literal">The literal.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptException">The literal is not a value the parameter accepts (gate 3).</exception>
    internal object ValueOf(ArgumentLiteral literal) => _read(literal);

    // A colour as "#rrggbb": a hash and six hexadecimal digits.
    private static OrbSolidColour? ParseColour(string text) =>
        text.Length == 7 && text[0] == '#' && int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb)
            ? new OrbSolidColour((byte)(rgb >> 16), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF))
            : null;

    // A number value as a decimal, or null for any other value.
    private static decimal? Number(ScriptValue value) =>
        value.Kind == ScriptValueKind.Number ? decimal.Parse(value.ToString(), CultureInfo.InvariantCulture) : null;

    // A text that is not empty, as it was written.
    private static string? NotEmpty(ScriptValue value) => value.Kind == ScriptValueKind.Text && value.ToString().Length > 0 ? value.ToString() : null;

    // An empty text is "empty"; any other value is not a text.
    private static string TextRefusal(ScriptValue value) => value.Kind == ScriptValueKind.Text ? "is empty" : Refused("a text")(value);

    // A plain name's refusal: an empty text is "empty", another text names its wrong characters' value ("is a name of letters,
    // digits, - and ., not the tone"), and a value that is not a text says what it is instead, so an unquoted 4, which YAML
    // reads as a number, is not refused as if its digits were wrong.
    private static string PlainRefusal(ScriptValue value) => value.Kind switch
    {
        ScriptValueKind.Text when value.ToString().Length == 0 => "is empty",
        ScriptValueKind.Text => Refused("a name of letters, digits, - and .")(value),
        ScriptValueKind.Number => $"must be a plain name of letters, digits, - and .; {value.Describe()} is a number",
        ScriptValueKind.Truth => $"must be a plain name of letters, digits, - and .; {value.Describe()} is a true/false value",
        _ => $"must be a plain name of letters, digits, - and .; it is {value.Describe()}",
    };

    // The refusal of a value a parameter does not accept: "is os, cpu or message, not gpu", the value bare.
    private static Func<ScriptValue, string> Refused(string accepts) =>
        value => $"is {accepts}, not {value.Describe()}";
}
