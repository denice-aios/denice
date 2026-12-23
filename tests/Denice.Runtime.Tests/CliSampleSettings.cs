// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Runtime.Tests;

/// <summary>
/// Local settings the settings command tests declare on each run's manager, so <c>set</c>, <c>null</c> and <c>reset</c> are
/// proved on settings only these tests own: a choice read at every use, a choice read at startup, and text that allows
/// null.
/// </summary>
internal static class CliSampleSettings
{
    /// <summary>A Local colour read at every use.</summary>
    internal static readonly Setting<string> Colour = Choice("cli-sample.colour", "The sample's colour.", SettingTiming.Immediate, "red", "green", "blue");

    /// <summary>A Local mode read at startup.</summary>
    internal static readonly Setting<string> Mode = Choice("cli-sample.mode", "The sample's mode.", SettingTiming.AtStartup, "a", "b");

    /// <summary>Local text that allows null, with a default that is not null.</summary>
    internal static readonly Setting<string?> Note = new(
        name: "cli-sample.note",
        description: "The sample's note.",
        defaultValue: "none yet",
        parseNonNull: text => new Ok<string?>(text),
        formatNonNull: value => value!,
        validate: _ => null,
        allowsNull: true,
        storage: SettingStorage.Local,
        allowCLI: false,
        timing: SettingTiming.Immediate);

    /// <summary>Gets all three, in the order they are declared.</summary>
    internal static Setting[] All => [Colour, Mode, Note];

    // A Local choice of words, the first the default.
    private static Setting<string> Choice(string name, string description, SettingTiming timing, params string[] words) => new(
        name: name,
        description: description,
        defaultValue: words[0],
        parseNonNull: text => new Ok<string>(text),
        formatNonNull: value => value,
        validate: value => System.Array.IndexOf(words, value) >= 0 ? null : Setting.Refusal(name, value, string.Join(" or ", words)),
        allowsNull: false,
        storage: SettingStorage.Local,
        allowCLI: false,
        timing: timing);
}
