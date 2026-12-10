// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Globalization;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;

namespace Denice.Runtime.Tests;

/// <summary>
/// The run settings (<c>run.record</c>, <c>run.duration</c>, <c>run.diagnosticsScript</c>) for a test layer while production
/// does not register them: the desktop declares and registers its own, and this assembly reads them by name
/// (<see cref="RunInputs"/>). A stand-in is added only for a name production has not registered, so once the desktop
/// registers them these tests use the real ones and no stand-in is added.
/// </summary>
internal static class RunSettingStandIns
{
    /// <summary>Adds to the layer a stand-in for each run setting production does not register.</summary>
    /// <param name="t">The test's layer.</param>
    internal static void AddWhereMissing(TestLayer t)
    {
        foreach (Setting standIn in new Setting[] { Path(RunInputs.Record), Duration(), Path(RunInputs.DiagnosticsScript) })
        {
            if (!ServiceLookup.All<Setting>().Any(setting => string.Equals(setting.Name, standIn.Name, StringComparison.Ordinal)))
            {
                t.Add(standIn);
            }
        }
    }

    private static Setting<string?> Path(string name) => new(
        name,
        "A run's path (stand-in).",
        null,
        text => new Ok<string?>(text.Length > 0 ? text : null),
        value => value ?? string.Empty,
        SettingTakesEffect.NextStart,
        saved: false,
        commandLine: true);

    private static Setting<TimeSpan?> Duration() => new(
        RunInputs.Duration,
        "A run's length in seconds (stand-in).",
        null,
        ParseSeconds,
        value => value is { } duration ? duration.TotalSeconds.ToString("R", CultureInfo.InvariantCulture) : string.Empty,
        SettingTakesEffect.NextStart,
        saved: false,
        commandLine: true);

    // A positive number of seconds; empty text is none.
    private static Result<TimeSpan?> ParseSeconds(string text)
    {
        if (text.Length == 0)
        {
            return new Ok<TimeSpan?>(null);
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && double.IsFinite(seconds) && seconds > 0
            ? new Ok<TimeSpan?>(TimeSpan.FromSeconds(seconds))
            : new Refused<TimeSpan?>($"'{text}' is not a valid value for run.duration");
    }
}
