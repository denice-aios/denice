// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// One earlier version of the settings a provider that keeps history can bring back: numbers 1 and up are the saved
/// copies of settings that loaded, newest first, and 0 is the original, every setting at its default (Tim,
/// pkg-d4e90c3ce176 broken-settings: "If last known good is original (reset) then that is just version 0.").
/// </summary>
/// <param name="Number">The version's number: 1 is the newest saved copy, 0 is the original.</param>
/// <param name="Saved">When the copy was saved, in UTC; <see langword="null"/> for the original.</param>
/// <param name="Values">The value of each setting the version sets, by name; empty means every default.</param>
/// <param name="Description">The version as one line for people:
/// <c>version 1 (saved 2026-11-17 09:30:00 UTC; updates.channel: stable)</c>.</param>
public sealed record SettingsVersion(int Number, DateTimeOffset? Saved, IReadOnlyDictionary<string, string> Values, string Description);
