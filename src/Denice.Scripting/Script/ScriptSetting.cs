// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Script;

/// <summary>One entry of a script's <c>settings</c>: a setting's name and its value for this run, as written.</summary>
/// <param name="Line">The 1-based line of the entry.</param>
/// <param name="Name">The setting's name, such as <c>orb.zoom</c>.</param>
/// <param name="Text">The value, as the script wrote it, such as <c>200%</c>.</param>
internal sealed record ScriptSetting(int Line, string Name, string Text);
