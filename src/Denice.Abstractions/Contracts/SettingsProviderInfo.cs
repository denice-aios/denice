// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>What a caller shows about a settings provider, from <see cref="ISettingsManager.Sources"/>.</summary>
/// <param name="Id">The provider's id.</param>
/// <param name="Name">The provider's name.</param>
/// <param name="Writable">Whether a change can be saved into it.</param>
public sealed record SettingsProviderInfo(SettingsProviderId Id, string Name, bool Writable);
