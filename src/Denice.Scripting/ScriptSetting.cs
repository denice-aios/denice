// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting;

/// <summary>One entry of a script's optional root <c>settings</c> mapping: a setting this run gives, as the script wrote it.</summary>
/// <param name="Line">The 1-based line the entry is on.</param>
/// <param name="Name">The setting's name, as written.</param>
/// <param name="Text">The value's text, or <see langword="null"/> for YAML's null (a plain <c>null</c> or <c>~</c>).</param>
public sealed record ScriptSetting(int Line, string Name, string? Text);
