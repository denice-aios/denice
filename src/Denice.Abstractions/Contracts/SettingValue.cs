// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A setting as <see cref="ISettings.Describe"/> tells it: the value code reads, which provider it came from, where a
/// change would be saved, whether a higher provider wins over that, and a restart value waiting for the next start.
/// </summary>
/// <param name="Setting">The setting.</param>
/// <param name="Text">The value code reads, as text, for display; code reads the typed value with <see cref="ISettings.Read{T}"/>.</param>
/// <param name="From">The provider the value came from.</param>
/// <param name="WritesTo">Where <see cref="ISettings.Change"/> saves; <see langword="null"/> when nothing can.</param>
/// <param name="OverriddenBy">A higher provider that wins over <paramref name="WritesTo"/>, or <see langword="null"/>.</param>
/// <param name="PendingText">A <see cref="SettingTakesEffect.NextStart"/> value saved but not yet in effect, or <see langword="null"/>.</param>
public sealed record SettingValue(
    Setting Setting,
    string Text,
    SettingsProviderId From,
    SettingsProviderId? WritesTo,
    SettingsProviderId? OverriddenBy,
    string? PendingText);
