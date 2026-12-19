// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Settings;

/// <summary>
/// The diagnostics-script provider: the values a diagnostics script's <c>settings</c> gives for its run, never saved
/// (Tim, Dec 16: shipped &lt; settings file &lt; diagnostics script &lt; command line). It holds every setting, and passes
/// through until a script gives one. It holds no values: each answer reads the shared <see cref="IScriptSettings"/>, which
/// it also tells of every setting read, so a setting read before the script was loaded is one the script may not give.
/// </summary>
internal sealed class ScriptSettingsProvider : INoticingSettingsProvider
{
    /// <summary>Initializes a new instance of the <see cref="ScriptSettingsProvider"/> class.</summary>
    internal ScriptSettingsProvider()
    {
    }

    /// <inheritdoc />
    public SettingsProviderId Id => Name;

    /// <summary>Gets the diagnostics-script provider's id.</summary>
    internal static SettingsProviderId Name { get; } = new("diagnostics-script");

    /// <inheritdoc />
    public bool Holds(Setting setting) => true;

    /// <inheritdoc />
    public SettingAnswer Answer(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return ServiceLookup.Get<IScriptSettings>().Answer(setting);
    }

    /// <inheritdoc />
    public void Noticed(Setting setting) => ServiceLookup.Get<IScriptSettings>().Noticed(setting);
}
