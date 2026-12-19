// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary>
/// A script that passed gate 2 (Shape): <c>language: denice-script/1</c>, its <c>settings</c> when it has them, and its
/// <c>run</c>.
/// </summary>
/// <param name="Run">The run's steps, in order.</param>
/// <param name="RunLastLine">The line the run's last part is on.</param>
internal sealed record ScriptDocument(IReadOnlyList<ScriptStep> Run, int RunLastLine)
{
    /// <summary>Gets the settings the script gives for its run, in the order written; empty when it has none.</summary>
    internal IReadOnlyList<ScriptSetting> Settings { get; init; } = [];
}
