// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The run settings (run-inputs-are-settings): where a desktop run is recorded and which diagnostics script it runs; the
/// script, not a timer, decides when a run ends (<c>application.stop</c>). They are this run's inputs, never saved (no
/// storage), given on the command line (<c>--recording.outputPath</c>, <c>--run.diagnosticsScript</c>), by a diagnostics
/// script's settings or by a test; none is set by default. Declared here so the desktop (which records and ends the run)
/// and the runtime (which runs the diagnostics script) read the same settings; listed with the desktop's declarations.
/// </summary>
public sealed record RunSettings
{
    /// <summary>Where the run is recorded: a new MP4 file; null records nothing.</summary>
    public static readonly Setting<string?> RecordingOutputPath = Path(
        "recording.outputPath",
        "Record the complete window to a new MP4 file.");

    /// <summary>The diagnostics script the run loads and runs from the boot show's thump; null runs no script.</summary>
    public static readonly Setting<string?> DiagnosticsScript = Path(
        "run.diagnosticsScript",
        "Run a diagnostics script from the boot show's thump. With --recording.outputPath, its end stops the recording and closes Denice.");

    // A path given for this run; empty text is no path.
    private static Setting<string?> Path(string name, string description) => new(
        name: name,
        description: description,
        defaultValue: null,
        parseNonNull: text => new Ok<string?>(text.Length > 0 ? text : null),
        formatNonNull: value => value ?? string.Empty,
        validate: _ => null,
        allowsNull: true,
        storage: SettingStorage.None,
        allowCLI: true,
        timing: SettingTiming.AtStartup);
}
