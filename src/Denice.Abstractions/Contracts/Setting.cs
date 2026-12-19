// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One setting, without its value type: what the catalog, the providers and every name-based read or write work with. A
/// setting states facts about itself only, never about providers; each provider decides from these facts whether it holds
/// the setting. It is data, not a service, and is never registered in the lookup: each feature declares its own
/// <see cref="Setting{T}"/> and lists it in its library's <see cref="ISettingDeclarations"/>; code reads it through
/// <see cref="ISettings"/>.
/// </summary>
public abstract record Setting
{
    /// <summary>Initializes a new instance of the <see cref="Setting"/> class. Only <see cref="Setting{T}"/> derives from it.</summary>
    /// <param name="name">The setting's name, such as <c>webengine.gpuProcess</c>.</param>
    /// <param name="description">Display text for command-line help and the settings UI.</param>
    /// <param name="takesEffect">When a change takes effect.</param>
    /// <param name="saved">Whether the setting may be saved (in <c>settings.yaml</c>).</param>
    /// <param name="commandLine">Whether the setting is accepted on the command line as <c>--&lt;name&gt;</c>.</param>
    private protected Setting(string name, string description, SettingTakesEffect takesEffect, bool saved, bool commandLine)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(description);
        Name = name;
        Description = description;
        TakesEffect = takesEffect;
        Saved = saved;
        CommandLine = commandLine;
    }

    /// <summary>Gets the setting's name, such as <c>webengine.gpuProcess</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the display text for command-line help and the settings UI.</summary>
    public string Description { get; }

    /// <summary>Gets when a change takes effect.</summary>
    public SettingTakesEffect TakesEffect { get; }

    /// <summary>Gets a value indicating whether the setting may be saved (<see langword="false"/> for the run settings).</summary>
    public bool Saved { get; }

    /// <summary>Gets a value indicating whether the setting is accepted on the command line as <c>--&lt;name&gt;</c>.</summary>
    public bool CommandLine { get; }

    /// <summary>Gets the default value as text.</summary>
    public abstract string DefaultText { get; }

    /// <summary>Checks a text the setting would be given.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Why the text is refused, or <see langword="null"/> when it is accepted.</returns>
    public abstract string? Problem(string text);

    /// <summary>
    /// Refuses a value a setting does not accept, in the one wording every setting uses: the value, the setting, and what it
    /// accepts.
    /// </summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="name">The setting's name.</param>
    /// <param name="text">The refused text.</param>
    /// <param name="allowed">What the setting accepts, for the message.</param>
    /// <returns>The refusal.</returns>
    public static Refused<T> Refuse<T>(string name, string text, string allowed) =>
        new($"'{text}' is not a valid value for {name}; use {allowed}");

    /// <summary>
    /// Reads a whole number written in plain decimal digits, with no sign and no leading zero, so every YAML reader reads the
    /// same integer (YAML 1.1 reads a leading-zero number such as <c>010</c> as octal). <c>0</c> on its own is a whole number.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="number">The number, or zero when the text is not one.</param>
    /// <returns><see langword="true"/> when the text is a whole number.</returns>
    public static bool TryParseWhole(string text, out int number)
    {
        ArgumentNullException.ThrowIfNull(text);
        number = 0;
        return (text.Length == 1 || !text.StartsWith('0'))
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>Writes a whole number in plain decimal digits, as <see cref="TryParseWhole"/> reads it back.</summary>
    /// <param name="number">The number.</param>
    /// <returns>The text.</returns>
    public static string FormatWhole(int number) => number.ToString(CultureInfo.InvariantCulture);
}
