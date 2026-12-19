// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Settings;

/// <summary>A settings version that can be restored, with the exact text that restores it.</summary>
/// <param name="Version">The version, with the value of each setting it sets, each already validated.</param>
/// <param name="Text">The exact <c>settings.yaml</c> text that restores the version.</param>
internal sealed record SettingsCandidate(SettingsVersion Version, string Text);
