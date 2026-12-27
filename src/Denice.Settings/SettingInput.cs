// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Settings;

/// <summary>One setting a launch source gives for this execution, as its input reader read it.</summary>
/// <param name="Name">The setting's name.</param>
/// <param name="Text">The value as text, or <see langword="null"/> for an explicit null.</param>
/// <param name="Source">Where the input was given, as a refusal names it: an option, such as
/// <c>--browser.debugPort</c>, or a script line, such as <c>Line 3</c>.</param>
public sealed record SettingInput(string Name, string? Text, string Source);
