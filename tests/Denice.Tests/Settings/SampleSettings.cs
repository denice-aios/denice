// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;

namespace Denice.Tests.Settings;

/// <summary>
/// Settings the settings tests declare on their own managers: one of each kind the specification names. Local and read at
/// every use; Local and read at startup (also accepted on the command line); Local text that allows both null and an empty
/// string; a None-storage run input from the command line; and a Server setting, which has no provider yet.
/// </summary>
internal static class SampleSettings
{
    /// <summary>A Local switch read at every use.</summary>
    internal static readonly Setting<bool> Enabled = new(
        name: "sample.enabled",
        description: "Whether the sample runs.",
        defaultValue: true,
        parseNonNull: text => text switch
        {
            "true" => new Ok<bool>(true),
            "false" => new Ok<bool>(false),
            _ => Setting.Refuse<bool>("sample.enabled", text, "true or false"),
        },
        formatNonNull: value => value ? "true" : "false",
        validate: _ => null,
        allowsNull: false,
        storage: SettingStorage.Local,
        allowCLI: false,
        timing: SettingTiming.Immediate);

    /// <summary>A Local choice of word read at every use.</summary>
    internal static readonly Setting<string> Channel = new(
        name: "sample.channel",
        description: "Which channel the sample follows.",
        defaultValue: "stable",
        parseNonNull: text => new Ok<string>(text),
        formatNonNull: value => value,
        validate: value => value is "stable" or "internal" or "pre-release" ? null : Setting.Refusal("sample.channel", value, "pre-release, internal or stable"),
        allowsNull: false,
        storage: SettingStorage.Local,
        allowCLI: false,
        timing: SettingTiming.Immediate);

    /// <summary>A Local number of hours read at every use: integer syntax, then a range.</summary>
    internal static readonly Setting<TimeSpan> Interval = new(
        name: "sample.checkIntervalHours",
        description: "Hours between the sample's checks.",
        defaultValue: TimeSpan.FromHours(6),
        parseNonNull: text => Setting.TryParseWhole(text, out int hours)
            ? new Ok<TimeSpan>(TimeSpan.FromHours(hours))
            : Setting.Refuse<TimeSpan>("sample.checkIntervalHours", text, "a whole number of hours from 1 to 720"),
        formatNonNull: value => Setting.FormatWhole((int)value.TotalHours),
        validate: value => value.TotalHours is >= 1 and <= 720 && value.TotalHours % 1 == 0
            ? null
            : Setting.Refusal("sample.checkIntervalHours", Setting.FormatWhole((int)value.TotalHours), "a whole number of hours from 1 to 720"),
        allowsNull: false,
        storage: SettingStorage.Local,
        allowCLI: false,
        timing: SettingTiming.Immediate);

    /// <summary>A Local setting read at startup, also accepted on the command line.</summary>
    internal static readonly Setting<string> GpuProcess = new(
        name: "sample.gpuProcess",
        description: "Where the sample's graphics run.",
        defaultValue: "own-process",
        parseNonNull: text => text is "own-process" or "in-process"
            ? new Ok<string>(text)
            : Setting.Refuse<string>("sample.gpuProcess", text, "in-process or own-process"),
        formatNonNull: value => value,
        validate: _ => null,
        allowsNull: false,
        storage: SettingStorage.Local,
        allowCLI: true,
        timing: SettingTiming.AtStartup);

    /// <summary>Local text read at startup that allows null and the empty string as distinct values; its default is null.</summary>
    internal static readonly Setting<string?> Label = new(
        name: "sample.label",
        description: "The sample's label.",
        defaultValue: null,
        parseNonNull: text => new Ok<string?>(text),
        formatNonNull: value => value!,
        validate: _ => null,
        allowsNull: true,
        storage: SettingStorage.Local,
        allowCLI: true,
        timing: SettingTiming.AtStartup);

    /// <summary>A run input: no storage, from the command line, a diagnostics script and tests only.</summary>
    internal static readonly Setting<string?> Record = new(
        name: "sample.record",
        description: "Where the sample records this run.",
        defaultValue: null,
        parseNonNull: text => new Ok<string?>(text.Length > 0 ? text : null),
        formatNonNull: value => value ?? string.Empty,
        validate: _ => null,
        allowsNull: true,
        storage: SettingStorage.None,
        allowCLI: true,
        timing: SettingTiming.AtStartup);

    /// <summary>A Server setting, accepted on the command line; no Server provider exists yet.</summary>
    internal static readonly Setting<string> Server = new(
        name: "sample.server",
        description: "The sample's server-kept choice.",
        defaultValue: "a",
        parseNonNull: text => new Ok<string>(text),
        formatNonNull: value => value,
        validate: value => value is "a" or "b" ? null : Setting.Refusal("sample.server", value, "a or b"),
        allowsNull: false,
        storage: SettingStorage.Server,
        allowCLI: true,
        timing: SettingTiming.Immediate);

    /// <summary>Gets every sample setting, in the order the tests declare them.</summary>
    internal static IReadOnlyList<Setting> All { get; } = [Enabled, Channel, Interval, GpuProcess, Label, Record, Server];

    /// <summary>Gets the sample settings <c>settings.yaml</c> may hold, in order.</summary>
    internal static IReadOnlyList<Setting> Local { get; } = [.. All.Where(setting => setting.Storage == SettingStorage.Local)];
}
