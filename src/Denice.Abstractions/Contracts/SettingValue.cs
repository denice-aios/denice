// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A setting as <see cref="ISettingsManager.Describe"/> tells it: the value <see cref="ISettings.Read{T}"/> returns, the
/// provider it came from, where a change would be saved, and a higher provider supplying the value instead of that one.
/// </summary>
/// <param name="Setting">The setting.</param>
/// <param name="Value">The value the read returns, of the setting's declared type; null when null is assigned.</param>
/// <param name="From">The provider the value came from.</param>
/// <param name="WritesTo">The provider a change or reset would modify; <see langword="null"/> when none can.</param>
/// <param name="OverriddenBy">A higher provider supplying the value instead of <paramref name="WritesTo"/>, or
/// <see langword="null"/>.</param>
public sealed record SettingValue(
    Setting Setting,
    object? Value,
    SettingsProviderId From,
    SettingsProviderId? WritesTo,
    SettingsProviderId? OverriddenBy);
