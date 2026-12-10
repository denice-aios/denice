// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One setting, without its value type: what the catalog, the providers and every name-based read or write work with. A
/// setting states facts about itself only, never about providers; each provider decides from these facts whether it holds
/// the setting. It is data, not a service: each feature declares its own <see cref="Setting{T}"/> and registers it with
/// <c>r.Add&lt;Setting&gt;(...)</c>; code reads it through <see cref="ISettings"/>.
/// </summary>
public abstract record Setting
{
    /// <summary>Initializes a new instance of the <see cref="Setting"/> class. Only <see cref="Setting{T}"/> derives from it.</summary>
    /// <param name="name">The setting's name, such as <c>webengine.gpuProcess</c>.</param>
    /// <param name="description">Display text for command-line help and the settings UI.</param>
    /// <param name="takesEffect">When a change takes effect.</param>
    /// <param name="saved">Whether the setting may be saved (in <c>settings.yaml</c>).</param>
    /// <param name="commandLine">Whether the setting is accepted on the command line as <c>--&lt;name&gt;</c>.</param>
    private protected Setting(string name, string description, SettingTakesEffect takesEffect, bool saved, bool commandLine)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(description);
        Name = name;
        Description = description;
        TakesEffect = takesEffect;
        Saved = saved;
        CommandLine = commandLine;
    }

    /// <summary>Gets the setting's name, such as <c>webengine.gpuProcess</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the display text for command-line help and the settings UI.</summary>
    public string Description { get; }

    /// <summary>Gets when a change takes effect.</summary>
    public SettingTakesEffect TakesEffect { get; }

    /// <summary>Gets a value indicating whether the setting may be saved (<see langword="false"/> for the run settings).</summary>
    public bool Saved { get; }

    /// <summary>Gets a value indicating whether the setting is accepted on the command line as <c>--&lt;name&gt;</c>.</summary>
    public bool CommandLine { get; }

    /// <summary>Gets the default value as text.</summary>
    public abstract string DefaultText { get; }

    /// <summary>Checks a text the setting would be given.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Why the text is refused, or <see langword="null"/> when it is accepted.</returns>
    public abstract string? Problem(string text);
}
