// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Settings;

/// <summary>What a <c>settings.yaml</c> text holds, as the migrated reader reads it.</summary>
/// <param name="Values">The value of each accepted Local setting it assigns, by name, each validated by its declaration.</param>
/// <param name="Retired">The retired or moved names it still holds, in the order they appear; their entries are dropped.</param>
internal sealed record SettingsFileContent(IReadOnlyDictionary<string, object?> Values, IReadOnlyList<string> Retired);
