// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Denice.Abstractions.Contracts;

namespace Denice.Tests.Settings;

/// <summary>
/// Settings the settings tests register on their own layer (production registers none yet): one of each kind the spec
/// names. Saved and read at once, saved and read once per run, and one for this run only from the command line.
/// </summary>
internal static class SampleSettings
{
    /// <summary>A saved switch that takes effect at once.</summary>
    internal static readonly Setting<bool> Enabled = new(
        "sample.enabled",
        "Whether the sample runs.",
        true,
        text => text switch
        {
            "true" => new Ok<bool>(true),
            "false" => new Ok<bool>(false),
            _ => new Refused<bool>($"'{text}' is not a valid value for sample.enabled; use true or false"),
        },
        value => value ? "true" : "false",
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);

    /// <summary>A saved choice of word that takes effect at once.</summary>
    internal static readonly Setting<string> Channel = new(
        "sample.channel",
        "Which channel the sample follows.",
        "stable",
        text => text is "stable" or "internal" or "pre-release"
            ? new Ok<string>(text)
            : new Refused<string>($"'{text}' is not a valid value for sample.channel; use pre-release, internal or stable"),
        value => value,
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);

    /// <summary>A saved number of hours that takes effect at once.</summary>
    internal static readonly Setting<TimeSpan> Interval = new(
        "sample.checkIntervalHours",
        "Hours between the sample's checks.",
        TimeSpan.FromHours(6),
        text => text.Length is > 0 and <= 3 && text[0] != '0' && text.All(char.IsAsciiDigit)
            && int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture) is var hours && hours <= 720
                ? new Ok<TimeSpan>(TimeSpan.FromHours(hours))
                : new Refused<TimeSpan>($"'{text}' is not a valid value for sample.checkIntervalHours; use a whole number of hours from 1 to 720"),
        value => ((int)value.TotalHours).ToString(CultureInfo.InvariantCulture),
        SettingTakesEffect.Immediately,
        saved: true,
        commandLine: false);

    /// <summary>A saved restart setting, also accepted on the command line.</summary>
    internal static readonly Setting<string> GpuProcess = new(
        "sample.gpuProcess",
        "Where the sample's graphics run.",
        "own-process",
        text => text is "own-process" or "in-process"
            ? new Ok<string>(text)
            : new Refused<string>($"'{text}' is not a valid value for sample.gpuProcess; use in-process or own-process"),
        value => value,
        SettingTakesEffect.NextStart,
        saved: true,
        commandLine: true);

    /// <summary>A run setting: never saved, from the command line and tests only.</summary>
    internal static readonly Setting<string?> Record = new(
        "sample.record",
        "Where the sample records this run.",
        null,
        text => new Ok<string?>(text.Length > 0 ? text : null),
        value => value ?? string.Empty,
        SettingTakesEffect.NextStart,
        saved: false,
        commandLine: true);

    /// <summary>Gets every sample setting, in the order the tests register them.</summary>
    internal static IReadOnlyList<Setting> All { get; } = [Enabled, Channel, Interval, GpuProcess, Record];

    /// <summary>Gets the sample settings <c>settings.yaml</c> may hold, in order.</summary>
    internal static IReadOnlyList<Setting> Saved { get; } = [.. All.Where(setting => setting.Saved)];
}
