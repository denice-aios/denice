// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;

namespace Denice.Tests.Settings;

/// <summary>
/// A provider a test adds to its layer to see how <see cref="ISettings"/> treats a provider it does not know: it answers
/// pass through for everything, and the test makes it report changes, as a provider does, through the internal
/// ISettingsChanges.
/// </summary>
internal sealed class SettingsProviderStub : ISettingsProvider
{
    private SettingsProviderStub(string id, out Action<string[]> report)
    {
        Id = new SettingsProviderId(id);
        SettingsProviderId reporting = Id;
        report = names => ServiceLookup.Get<ISettingsChanges>().Changed(
            reporting, names.ToDictionary(name => name, _ => SettingAnswer.PassThrough, StringComparer.Ordinal));
    }

    /// <inheritdoc />
    public SettingsProviderId Id { get; }

    /// <inheritdoc />
    public bool Holds(Setting setting) => true;

    /// <inheritdoc />
    public SettingAnswer Answer(Setting setting) => SettingAnswer.PassThrough;

    /// <summary>Makes a stub.</summary>
    /// <param name="id">The provider's id.</param>
    /// <param name="report">Makes the stub report a change to the named settings.</param>
    /// <returns>The stub.</returns>
    internal static ISettingsProvider Create(string id, out Action<string[]> report) => new SettingsProviderStub(id, out report);

    /// <summary>Makes a stub that never reports a change.</summary>
    /// <param name="id">The provider's id.</param>
    /// <returns>The stub.</returns>
    internal static ISettingsProvider Create(string id) => Create(id, out _);
}
