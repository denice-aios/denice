// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The name a settings provider declares for itself (<c>test</c>, <c>command-line</c>, <c>diagnostics</c>,
/// <c>settings.yaml</c>, <c>shipped</c>): a type of its own, so a plain string is never taken for one.
/// <see cref="SettingValue"/> holds these instead of the providers, and <see cref="ISettingsManager.Sources"/> lists them.
/// </summary>
/// <param name="Value">The provider's name.</param>
public readonly record struct SettingsProviderId(string Value)
{
    /// <summary>Gets the provider's name, as shown.</summary>
    /// <returns>The name.</returns>
    public override string ToString() => Value;
}
