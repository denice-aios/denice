// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting.Actions;

/// <summary>One word an action's parameter accepts, and the value the action is called with for it.</summary>
/// <param name="Word">The word the script writes, such as <c>os</c>.</param>
/// <param name="Value">The value the action receives, such as <c>DiagnosticsCard.Os</c>.</param>
internal sealed record ActionChoice(string Word, object Value);
