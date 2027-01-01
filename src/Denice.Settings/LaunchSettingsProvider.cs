// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>
/// A launch source's values for this execution, never saved: the command line's (it accepts a setting whose
/// <see cref="Setting.AllowCLI"/> is true) or the Diagnostics script's (it accepts every declared setting). Populated once,
/// from an input batch already validated in full, and read-only after that, so it is never dirty.
/// </summary>
internal sealed class LaunchSettingsProvider : ISettingsProvider
{
    private readonly Func<Setting, bool> accepts;
    private readonly ProviderAssignments values;

    /// <summary>Initializes a new instance of the <see cref="LaunchSettingsProvider"/> class.</summary>
    /// <param name="id">The source's id.</param>
    /// <param name="accepts">Which settings the source accepts.</param>
    /// <param name="values">The value of each setting the source assigns, by name, each already validated.</param>
    internal LaunchSettingsProvider(SettingsProviderId id, Func<Setting, bool> accepts, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(accepts);
        ArgumentNullException.ThrowIfNull(values);
        Id = id;
        this.accepts = accepts;
        this.values = new ProviderAssignments(values);
    }

    /// <inheritdoc />
    public SettingsProviderId Id { get; }

    /// <inheritdoc />
    public bool Accepts(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return accepts(setting);
    }

    /// <inheritdoc />
    public SettingAssignment Read(Setting setting) => values.Read(setting);

    /// <inheritdoc />
    public bool IsDirty(Setting setting) => false;
}
