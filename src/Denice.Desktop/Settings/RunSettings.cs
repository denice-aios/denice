// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Settings;

/// <summary>
/// The run settings (run-inputs-are-settings): how a desktop run is recorded, how long it lasts and which diagnostics
/// script it runs. They are this run's inputs, never saved, given on the command line (<c>--run.record</c>,
/// <c>--run.duration</c>, <c>--run.diagnosticsScript</c>) or by a test; none is set by default. Registered in this
/// assembly's Register method.
/// </summary>
internal static class RunSettings
{
    /// <summary>Where the run is recorded: a new MP4 file; none records nothing.</summary>
    internal static readonly Setting<string?> Record = Path(
        "run.record",
        "Record the complete window to a new MP4 file.");

    /// <summary>How long the run lasts before Denice closes and finishes its recording; none runs until it is closed.</summary>
    internal static readonly Setting<TimeSpan?> Duration = new(
        "run.duration",
        "Close after this many seconds and finalize recording.",
        null,
        ParseSeconds,
        value => value is { } duration ? duration.TotalSeconds.ToString("R", CultureInfo.InvariantCulture) : string.Empty,
        SettingTakesEffect.NextStart,
        saved: false,
        commandLine: true);

    /// <summary>The diagnostics script the run loads and runs once the boot show finishes; none runs no script.</summary>
    internal static readonly Setting<string?> DiagnosticsScript = Path(
        "run.diagnosticsScript",
        "Run a diagnostics script once the boot show finishes. With --run.record, its end stops the recording and closes Denice.");

    /// <summary>Gets every run setting, in the order they are registered.</summary>
    internal static Setting[] All => [Record, Duration, DiagnosticsScript];

    // A path given for this run; empty text is none.
    private static Setting<string?> Path(string name, string description) => new(
        name,
        description,
        null,
        text => new Ok<string?>(text.Length > 0 ? text : null),
        value => value ?? string.Empty,
        SettingTakesEffect.NextStart,
        saved: false,
        commandLine: true);

    // A positive, finite number of seconds that fits a TimeSpan; empty text is none.
    private static Result<TimeSpan?> ParseSeconds(string text)
    {
        if (text.Length == 0)
        {
            return new Ok<TimeSpan?>(null);
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
            && double.IsFinite(seconds) && seconds > 0 && seconds <= TimeSpan.MaxValue.TotalSeconds
                ? new Ok<TimeSpan?>(TimeSpan.FromSeconds(seconds))
                : new Refused<TimeSpan?>($"'{text}' is not a valid value for run.duration; use a positive number of seconds");
    }
}
