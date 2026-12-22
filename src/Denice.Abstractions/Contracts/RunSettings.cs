// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The run settings (run-inputs-are-settings): how a desktop run is recorded and which diagnostics script it runs; the
/// script, not a timer, decides when a run ends (<c>application.stop</c>). They are this run's inputs, never saved, given on
/// the command line (<c>--run.record</c>, <c>--run.diagnosticsScript</c>) or by a test; none is set by default. Declared here so the
/// desktop (which records and ends the run) and the runtime (which runs the diagnostics script) read the same settings;
/// registered once, in Denice.Desktop's Register method, which every composition that runs the desktop includes.
/// </summary>
public sealed record RunSettings
{
    /// <summary>Where the run is recorded: a new MP4 file; none records nothing.</summary>
    public static readonly Setting<string?> Record = Path(
        "run.record",
        "Record the complete window to a new MP4 file.");

    /// <summary>The diagnostics script the run loads and runs from the boot show's thump; none runs no script.</summary>
    public static readonly Setting<string?> DiagnosticsScript = Path(
        "run.diagnosticsScript",
        "Run a diagnostics script from the boot show's thump. With --run.record, its end stops the recording and closes Denice.");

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
}
