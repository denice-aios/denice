// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>One provider's current assignment for a setting, from <see cref="ISettingsManager.Inspect"/>.</summary>
/// <param name="Provider">The provider's id.</param>
/// <param name="Current">The provider's current assignment.</param>
/// <param name="IsDirty">Whether the provider's current assignment of an <see cref="SettingTiming.AtStartup"/> setting
/// differs from the assignment it loaded.</param>
public sealed record ProviderSettingValue(
    SettingsProviderId Provider,
    SettingAssignment Current,
    bool IsDirty);
