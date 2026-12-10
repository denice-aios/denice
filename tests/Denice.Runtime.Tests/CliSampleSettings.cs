// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Runtime.Tests;

/// <summary>
/// Saved settings the settings command tests register on their own layer, so <c>set</c>, <c>reset</c>, <c>history</c> and
/// <c>restore</c> are proved on settings that only these tests own: one that takes effect at once and one that waits for
/// the next start.
/// </summary>
internal static class CliSampleSettings
{
    /// <summary>A saved colour that takes effect at once.</summary>
    internal static readonly Setting<string> Colour = Choice("cli-sample.colour", "The sample's colour.", SettingTakesEffect.Immediately, "red", "green", "blue");

    /// <summary>A saved mode that takes effect at the next start.</summary>
    internal static readonly Setting<string> Mode = Choice("cli-sample.mode", "The sample's mode.", SettingTakesEffect.NextStart, "a", "b");

    /// <summary>Gets both, in the order they are registered.</summary>
    internal static Setting[] All => [Colour, Mode];

    // A saved choice of words, the first the default.
    private static Setting<string> Choice(string name, string description, SettingTakesEffect takesEffect, params string[] words) => new(
        name,
        description,
        words[0],
        text => System.Array.IndexOf(words, text) >= 0
            ? new Ok<string>(text)
            : new Refused<string>($"'{text}' is not a valid value for {name}; use {string.Join(" or ", words)}"),
        value => value,
        takesEffect,
        saved: true,
        commandLine: false);
}
