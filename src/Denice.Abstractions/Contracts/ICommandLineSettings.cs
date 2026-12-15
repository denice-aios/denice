// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The one way a command-line value reaches a setting: the parsed settings options (<c>--&lt;setting name&gt;</c>) go to
/// the command-line provider here, once, before the command runs. Never saved.
/// </summary>
public interface ICommandLineSettings
{
    /// <summary>Gives the command-line provider the values the command line set.</summary>
    /// <param name="values">Each setting the command line set, with its text.</param>
    /// <returns>Why each refused value was refused; empty when all were accepted. Nothing is applied when any is refused.</returns>
    IReadOnlyList<string> Apply(IReadOnlyDictionary<Setting, string> values);

    /// <summary>The command line's value for a setting, or pass through when it gave none.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The answer.</returns>
    SettingAnswer Answer(Setting setting);

    /// <summary>The command-line option that gives a setting: <c>--&lt;setting name&gt;</c>.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The option's name.</returns>
    string OptionName(Setting setting);
}
