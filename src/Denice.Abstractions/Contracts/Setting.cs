// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One setting's declaration, without its value type: what the manager, the providers and every name-based read or write
/// work with. It states its own rules once: its name, type, default, validation, storage, command-line permission and
/// timing. It is data, not a service, and is never registered in the lookup: each feature declares its own
/// <see cref="Setting{T}"/> and lists it in a plain list it exposes; code reads it through <see cref="ISettings"/>.
/// </summary>
public abstract record Setting
{
    /// <summary>Initializes a new instance of the <see cref="Setting"/> class. Only <see cref="Setting{T}"/> derives from it.</summary>
    private protected Setting()
    {
    }

    /// <summary>Gets the setting's name, such as <c>browser.debugPort</c>.</summary>
    public abstract string Name { get; }

    /// <summary>Gets the display text for command-line help and the settings UI.</summary>
    public abstract string Description { get; }

    /// <summary>Gets the setting's declared value type.</summary>
    public abstract Type ValueType { get; }

    /// <summary>Gets the value the Default provider supplies.</summary>
    public abstract object? DefaultValue { get; }

    /// <summary>Gets a value indicating whether null is a legal value.</summary>
    public abstract bool AllowsNull { get; }

    /// <summary>Gets where the setting is saved persistently.</summary>
    public abstract SettingStorage Storage { get; }

    /// <summary>Gets a value indicating whether the command line may supply the setting as <c>--&lt;name&gt;</c>.</summary>
    public abstract bool AllowCLI { get; }

    /// <summary>Gets when code intends to read the setting.</summary>
    public abstract SettingTiming Timing { get; }

    /// <summary>Reads a text as this setting's value, then validates it; a null text is a null value.</summary>
    /// <param name="text">The text, or <see langword="null"/> for null.</param>
    /// <returns>The value, or why it is refused.</returns>
    public abstract Result<object?> Parse(string? text);

    /// <summary>Writes a value as the text <see cref="Parse"/> reads back.</summary>
    /// <param name="value">A value of the setting's type, or null.</param>
    /// <returns>The text, or <see langword="null"/> for null.</returns>
    public abstract string? Format(object? value);

    /// <summary>Checks a value against the setting's type, null permission and allowed values.</summary>
    /// <param name="value">The value.</param>
    /// <returns>Why the value is refused, or <see langword="null"/> when it is accepted.</returns>
    public abstract string? Validate(object? value);

    /// <summary>Compares two values with the setting's typed equality.</summary>
    /// <param name="left">One value.</param>
    /// <param name="right">The other value.</param>
    /// <returns><see langword="true"/> when they are equal.</returns>
    public abstract bool ValuesEqual(object? left, object? right);

    /// <summary>
    /// Refuses a text a setting does not accept, in the one wording every setting uses: the value, the setting, and what it
    /// accepts.
    /// </summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="name">The setting's name.</param>
    /// <param name="text">The refused text.</param>
    /// <param name="allowed">What the setting accepts, for the message.</param>
    /// <returns>The refusal.</returns>
    public static Refused<T> Refuse<T>(string name, string text, string allowed) => new(Refusal(name, text, allowed));

    /// <summary>Words the refusal of a value a setting does not accept, as <see cref="Refuse{T}"/> does.</summary>
    /// <param name="name">The setting's name.</param>
    /// <param name="text">The refused value, as text.</param>
    /// <param name="allowed">What the setting accepts, for the message.</param>
    /// <returns>The refusal's words.</returns>
    public static string Refusal(string name, string text, string allowed) =>
        $"'{text}' is not a valid value for {name}; use {allowed}";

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
