// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Scripting.Script;

/// <summary>A script that passed gate 2 (Shape): <c>language: denice-script/1</c>, its optional <c>settings</c> and its
/// <c>run</c>.</summary>
/// <param name="Settings">The settings the script gives, in order; empty when it has no <c>settings</c> mapping.</param>
/// <param name="Run">The run's steps, in order.</param>
/// <param name="RunLastLine">The line the run's last part is on.</param>
internal sealed record ScriptDocument(IReadOnlyList<ScriptSetting> Settings, IReadOnlyList<ScriptStep> Run, int RunLastLine);
