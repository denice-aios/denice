// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>What a caller shows about a settings provider, from <see cref="ISettings.Provider"/>.</summary>
/// <param name="Name">The provider's name.</param>
/// <param name="Writable">Whether <see cref="ISettings.Change"/> can save into it.</param>
public sealed record SettingsProviderInfo(string Name, bool Writable);
