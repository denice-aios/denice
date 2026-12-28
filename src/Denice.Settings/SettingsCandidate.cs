// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Settings;

/// <summary>A saved copy of the settings automatic recovery can put back, with the text that puts it back.</summary>
/// <param name="Content">What the copy holds, read by the migrated reader.</param>
/// <param name="Text">The text <c>settings.yaml</c> gets when the copy is put back.</param>
/// <param name="Description">The copy as one line for people: <c>version 1 (saved 2026-11-17 09:30:00 UTC; browser.debugPort: 9222)</c>.</param>
internal sealed record SettingsCandidate(SettingsFileContent Content, string Text, string Description);
