// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Settings;

/// <summary>
/// The text rules the desktop's settings share: how a refused value is described, and how a whole number is read and
/// written. One place, so every desktop setting refuses and formats the same way.
/// </summary>
internal static class SettingText
{
    /// <summary>Describes a value a setting does not accept, naming what it does accept.</summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="name">The setting's name.</param>
    /// <param name="text">The refused text.</param>
    /// <param name="allowed">What the setting accepts, for the message.</param>
    /// <returns>The refusal.</returns>
    internal static Refused<T> Refuse<T>(string name, string text, string allowed) =>
        new($"'{text}' is not a valid value for {name}; use {allowed}");

    /// <summary>Reads a whole number written in plain decimal digits, with no sign.</summary>
    /// <param name="text">The text.</param>
    /// <param name="number">The number, or zero when the text is not one.</param>
    /// <returns><see langword="true"/> when the text is a whole number.</returns>
    internal static bool TryWhole(string text, out int number) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);

    /// <summary>Writes a whole number in plain decimal digits.</summary>
    /// <param name="number">The number.</param>
    /// <returns>The text.</returns>
    internal static string Whole(int number) => number.ToString(CultureInfo.InvariantCulture);
}
