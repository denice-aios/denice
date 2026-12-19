// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The values a diagnostics script's <c>settings</c> gives for its run, never saved (Tim, Dec 16): the diagnostics-script
/// settings provider answers them, above the settings file and below the command line. It may give any registered setting
/// except one already read before the script was loaded: until the script is loaded every setting read is noted
/// (<see cref="Noticed"/>), and the script's values reach the provider once, through <see cref="Apply"/>, after the
/// script has passed its gates.
/// </summary>
public interface IScriptSettings
{
    /// <summary>Notes that a setting was read; one read before the script was loaded is one the script may not give.</summary>
    /// <param name="setting">The setting read.</param>
    void Noticed(Setting setting);

    /// <summary>Says why a script may not give a setting this text.</summary>
    /// <param name="setting">The registered setting.</param>
    /// <param name="text">The value, as the script wrote it.</param>
    /// <returns>The reason, without a final full stop, such as <c>run.diagnosticsScript was read before this script was
    /// loaded</c>, or the setting's own refusal; <see langword="null"/> when it may.</returns>
    string? Problem(Setting setting, string text);

    /// <summary>
    /// Gives the provider the script's values, once the script has been loaded; from then on it answers them, and stops
    /// noting reads. Checked first with <see cref="Problem"/>; a value with a problem is a bug in the caller.
    /// </summary>
    /// <param name="values">Each setting the script gives, with its text.</param>
    void Apply(IReadOnlyDictionary<Setting, string> values);

    /// <summary>The script's value for a setting, or pass through when it gave none.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The answer.</returns>
    SettingAnswer Answer(Setting setting);
}
