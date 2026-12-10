// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;

namespace Denice.TestHelpers;

/// <summary>
/// A test's instructions to its layer's one test settings provider (<see cref="TestLayer.Settings"/>): override a setting
/// with the test's value, halt it, or pass it through. Every setting starts passing through, so a test names only the
/// settings it changes and every other one reads what the providers below answer: the test process's in-memory
/// settings.yaml on an ordinary layer, the test run's settings.yaml on a real layer.
/// </summary>
public sealed class TestSettings
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, SettingAnswer> answers = new(StringComparer.Ordinal);
    private readonly SettingsProviderId provider;

    /// <summary>Initializes a new instance of the <see cref="TestSettings"/> class.</summary>
    /// <param name="provider">The id of the test provider these instructions are for.</param>
    internal TestSettings(SettingsProviderId provider) => this.provider = provider;

    /// <summary>Gives a setting the test's value.</summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    /// <param name="setting">The setting.</param>
    /// <param name="value">The value the test reads.</param>
    /// <returns>These instructions, for the next one.</returns>
    public TestSettings Override<T>(Setting<T> setting, T value)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return Answer(setting, SettingAnswer.Value(setting.Format(value)));
    }

    /// <summary>Makes every use of a setting fail, naming the setting and the test provider.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>These instructions, for the next one.</returns>
    public TestSettings Halt(Setting setting) => Answer(setting, SettingAnswer.Halt);

    /// <summary>Leaves a setting to the providers below.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>These instructions, for the next one.</returns>
    public TestSettings PassThrough(Setting setting) => Answer(setting, SettingAnswer.PassThrough);

    /// <summary>Gets the instruction for a setting.</summary>
    /// <param name="setting">The setting.</param>
    /// <returns>The test's value, halt, or pass through.</returns>
    internal SettingAnswer For(Setting setting)
    {
        lock (gate)
        {
            return answers.GetValueOrDefault(setting.Name, SettingAnswer.PassThrough);
        }
    }

    // Records the instruction and tells the settings door, on the test's own flow of work, that the setting changed.
    private TestSettings Answer(Setting setting, SettingAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(setting);
        SettingAnswer before;
        lock (gate)
        {
            before = answers.GetValueOrDefault(setting.Name, SettingAnswer.PassThrough);
            answers[setting.Name] = answer;
        }

        ServiceLookup.Get<ISettingsChanges>().Changed(provider, new Dictionary<string, SettingAnswer>(StringComparer.Ordinal) { [setting.Name] = before });
        return this;
    }
}
