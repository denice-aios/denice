// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Settings;

namespace Denice.TestHelpers;

/// <summary>
/// A test's controls over its layer's Test provider (<see cref="TestLayer.Settings"/>), and the provider's store: override
/// a setting with the test's value (null included), halt it, pass it through, or reset every one. An override is
/// validated and written through the layer's real settings manager, as an application change is; Halt is stored apart
/// from the values, and removing a setting's assignment removes its halt too. A setting the test does not name reads
/// through to the existing manager below, which the test never changes.
/// </summary>
public sealed class TestSettings
{
    private readonly Lock gate = new();
    private readonly HashSet<string> halted = new(StringComparer.Ordinal);
    private readonly ProviderAssignments assignments = new(new Dictionary<string, object?>(StringComparer.Ordinal));
    private ISettingsManager? manager;

    /// <summary>Initializes a new instance of the <see cref="TestSettings"/> class, empty.</summary>
    internal TestSettings()
    {
    }

    /// <summary>Gives a setting the test's value through the manager's typed validation.</summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="setting">The setting.</param>
    /// <param name="value">The value the test reads; null when the setting allows it.</param>
    /// <returns>These controls, for the next one.</returns>
    /// <exception cref="InvalidOperationException">The setting refuses the value.</exception>
    public TestSettings Override<T>(Setting<T> setting, T value) => Done(Manager().ChangeValue(setting, value));

    /// <summary>Makes every read of a setting fail, naming the setting and the Test provider.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>These controls, for the next one.</returns>
    public TestSettings Halt(Setting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (gate)
        {
            halted.Add(setting.Name);
        }

        return this;
    }

    /// <summary>Removes a setting's Test assignment and halt, so its next read reaches the existing manager.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>These controls, for the next one.</returns>
    public TestSettings PassThrough(Setting setting) => Done(Manager().Reset(setting));

    /// <summary>Removes every Test assignment and halt, so every read reaches the existing manager.</summary>
    /// <returns>These controls, for the next one.</returns>
    public TestSettings ResetAll()
    {
        lock (gate)
        {
            halted.Clear();
            assignments.Publish(new Dictionary<string, object?>(StringComparer.Ordinal));
        }

        return this;
    }

    /// <summary>Connects the controls to the layer's manager, once it is made over the provider that answers from them.</summary>
    /// <param name="layerManager">The layer's settings manager.</param>
    internal void Use(ISettingsManager layerManager) => manager = layerManager;

    /// <summary>Gets the Test provider's current assignment, or fails a halted setting.</summary>
    /// <param name="setting">The setting.</param>
    /// <param name="provider">The Test provider's id, for the failure.</param>
    /// <returns>The assignment.</returns>
    /// <exception cref="InvalidOperationException">The setting is halted.</exception>
    internal SettingAssignment Read(Setting setting, SettingsProviderId provider)
    {
        lock (gate)
        {
            return halted.Contains(setting.Name)
                ? throw new InvalidOperationException($"{setting.Name} is halted by the {provider} settings provider.")
                : assignments.Read(setting);
        }
    }

    /// <summary>Gets whether the Test provider's assignment of an AtStartup setting differs from its initial one.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns><see langword="true"/> when it is dirty.</returns>
    internal bool IsDirty(Setting setting)
    {
        lock (gate)
        {
            return assignments.IsDirty(setting);
        }
    }

    /// <summary>Stores an assignment the manager validated, removing the setting's halt.</summary>
    /// <param name="setting">The setting.</param>
    /// <param name="assignment">The assignment; unassigned removes it.</param>
    internal void Write(Setting setting, SettingAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (gate)
        {
            halted.Remove(setting.Name);
            assignments.Publish(assignments.With(setting, assignment));
        }
    }

    private ISettingsManager Manager() => manager ?? throw new InvalidOperationException("The test settings have no manager yet.");

    private TestSettings Done(Result<SettingValue> written) => written.Match(
        _ => this,
        problem => throw new InvalidOperationException($"The test's setting was refused: {problem}."));
}
