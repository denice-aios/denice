// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Values;

namespace Denice.Scripting.Actions;

/// <summary>
/// One parameter of an action: its name, the values it accepts, and the C# type the action takes it as. Gate 3 checks a
/// script's argument against it: <c>Line 5: parameter card: is os, cpu or message, not gpu.</c>. A parameter is one of a
/// closed set of words, a number of seconds, or a text; a parameter that goes only with one word of another parameter (the
/// message of <c>card: message</c>) is needed with that word and refused without it; a parameter that may be left out
/// (<see cref="Optional"/>) takes its fallback when it is. Its messages name it as <c>parameter &lt;name&gt;:</c> and a
/// refused value bare, as the script wrote it.
/// </summary>
internal sealed class ActionParameter
{
    private readonly Func<ScriptValue, object?> _convert;
    private readonly Func<ScriptValue, string> _refusal;

    private ActionParameter(string name, Type type, Func<ScriptValue, object?> convert, Func<ScriptValue, string> refusal, ParameterCondition? condition)
    {
        Name = name;
        Type = type;
        _convert = convert;
        _refusal = refusal;
        Condition = condition;
    }

    private ActionParameter(ActionParameter parameter, object? fallback, string? apartFrom)
        : this(parameter.Name, parameter.Type, parameter._convert, parameter._refusal, parameter.Condition)
    {
        CanLeaveOut = true;
        Fallback = fallback;
        ApartFrom = apartFrom;
    }

    private ActionParameter(string name, RefusedParameter refused)
        : this(name, typeof(void), _ => null, _ => string.Empty, condition: null)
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

    /// <summary>Makes a parameter that accepts a number of seconds greater than zero, such as <c>3</c> or <c>0.1</c>.</summary>
    /// <param name="name">The parameter's name.</param>
    /// <returns>The parameter, taken as a <see cref="TimeSpan"/>.</returns>
    internal static ActionParameter Seconds(string name) => new(
        name,
        typeof(TimeSpan),
        value => value.Kind == ScriptValueKind.Number && decimal.Parse(value.ToString(), CultureInfo.InvariantCulture) is var seconds && seconds > 0
            ? TimeSpan.FromSeconds((double)seconds)
            : null,
        Refused("a number greater than 0"),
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
    /// <param name="value">The argument's literal.</param>
    /// <param name="line">The argument's line.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ScriptException">The argument is not a value the parameter accepts (gate 3).</exception>
    internal object Convert(ScriptValue value, int line) =>
        _convert(value) ?? throw new ScriptException(ScriptGate.Meaning, line, $"{Called} {_refusal(value)}.");

    // A colour as "#rrggbb": a hash and six hexadecimal digits.
    private static OrbSolidColour? ParseColour(string text) =>
        text.Length == 7 && text[0] == '#' && int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb)
            ? new OrbSolidColour((byte)(rgb >> 16), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF))
            : null;

    // A text that is not empty, as it was written.
    private static string? NotEmpty(ScriptValue value) => value.Kind == ScriptValueKind.Text && value.ToString().Length > 0 ? value.ToString() : null;

    // An empty text is "empty"; any other value is not a text.
    private static string TextRefusal(ScriptValue value) => value.Kind == ScriptValueKind.Text ? "is empty" : Refused("a text")(value);

    // The refusal of a value a parameter does not accept: "is os, cpu or message, not gpu", the value bare.
    private static Func<ScriptValue, string> Refused(string accepts) =>
        value => $"is {accepts}, not {value.Describe()}";
}
