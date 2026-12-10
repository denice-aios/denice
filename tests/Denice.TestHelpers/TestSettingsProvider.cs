// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>
/// The test provider (Tim, 2026-12-09: "we add a new settings provier (with highest priority) then the test can override
/// any setting, halt it , or pass it through."): every test layer starts with one, empty, on top of production's
/// providers. A setting the test does not name passes through (or, on a real-platform layer, halts). It is not a production provider and is
/// never in the production registration. A test never builds one; it gives instructions through
/// <see cref="TestLayer.Settings"/>. No mocks of settings: tests read through the real <see cref="ISettings"/>.
/// </summary>
internal sealed class TestSettingsProvider : ISettingsProvider
{
    private readonly TestSettings instructions;

    private TestSettingsProvider(SettingsProviderId id, TestSettings instructions)
    {
        Id = id;
        this.instructions = instructions;
    }

    /// <inheritdoc />
    public SettingsProviderId Id { get; }

    /// <inheritdoc />
    public bool Holds(Setting setting) => true;

    /// <inheritdoc />
    public SettingAnswer Answer(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return instructions.For(setting);
    }

    /// <summary>Makes a layer's test provider.</summary>
    /// <param name="id">The provider's id on its layer.</param>
    /// <param name="instructions">The instructions it answers from.</param>
    /// <returns>The provider.</returns>
    internal static ISettingsProvider Create(SettingsProviderId id, TestSettings instructions) => new TestSettingsProvider(id, instructions);
}
