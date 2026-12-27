// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Settings;

namespace Denice.TestHelpers;

/// <summary>
/// The Test provider (Tim, 2026-12-09: "we add a new settings provier (with highest priority) then the test can override
/// any setting, halt it , or pass it through."): the first, writable provider of each test layer's real settings manager.
/// It accepts every declared setting and answers from its layer's <see cref="TestSettings"/>, which holds the assigned
/// values (null included) and the separate Halt control; the manager validates each value before it writes it here. A test
/// never builds one; it gives instructions through <see cref="TestLayer.Settings"/>. No mocks of settings: tests read
/// through the real manager.
/// </summary>
internal sealed class TestSettingsProvider : IWritableSettingsProvider
{
    private readonly TestSettings store;

    private TestSettingsProvider(TestSettings store) => this.store = store;

    /// <inheritdoc />
    public SettingsProviderId Id => SettingsSources.Test;

    /// <inheritdoc />
    public bool Accepts(Setting setting) => true;

    /// <inheritdoc />
    public SettingAssignment Read(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return store.Read(setting, Id);
    }

    /// <inheritdoc />
    public bool IsDirty(Setting setting) => store.IsDirty(setting);

    /// <inheritdoc />
    public string? Write(Setting setting, SettingAssignment assignment)
    {
        store.Write(setting, assignment);
        return null;
    }

    /// <summary>Makes a layer's Test provider over its store.</summary>
    /// <param name="store">The layer's test settings, which the provider answers from.</param>
    /// <returns>The provider.</returns>
    internal static IWritableSettingsProvider Create(TestSettings store) => new TestSettingsProvider(store);
}
