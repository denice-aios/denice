// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Settings;

namespace Denice.TestHelpers;

/// <summary>
/// The read-only bridge from a test layer's settings manager to the existing manager below it: it answers every setting
/// with the value the existing manager's <see cref="ISettingsManager.Describe"/> resolves, through the same resolution as
/// its reads, so null stays assigned and a read error there stays a read error. It borrows the existing manager and never
/// writes, recalculates or copies its settings; it has no store of its own, so it is never dirty.
/// </summary>
internal sealed class ReadThroughProvider : ISettingsProvider
{
    private readonly ISettingsManager existing;

    /// <summary>Initializes a new instance of the <see cref="ReadThroughProvider"/> class.</summary>
    /// <param name="existing">The existing manager it reads through to; borrowed, not owned.</param>
    internal ReadThroughProvider(ISettingsManager existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        this.existing = existing;
    }

    /// <inheritdoc />
    public SettingsProviderId Id => SettingsSources.ReadThrough;

    /// <inheritdoc />
    public bool Accepts(Setting setting) => true;

    /// <inheritdoc />
    public SettingAssignment Read(Setting setting) => SettingAssignment.Assigned(existing.Describe(setting).Value);

    /// <inheritdoc />
    public bool IsDirty(Setting setting) => false;
}
