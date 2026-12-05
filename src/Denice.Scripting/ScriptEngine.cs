// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Scripting.Actions;
using Denice.Scripting.Run;
using Denice.Scripting.Script;
using Denice.Scripting.Values;
using Denice.Yaml;

namespace Denice.Scripting;

/// <summary>
/// Loads diagnostics scripts: read (gate 1), check Shape, Meaning and Rules (gates 2 to 4), and build the expression
/// tree. A script that fails a gate never starts, and the error names the line (Tim: "It must be capable of being
/// validated as legal.").
/// </summary>
public sealed class ScriptEngine
{
    private readonly ActionCatalogue _actions;
    private readonly IScriptFacts _facts;

    private ScriptEngine(ActionCatalogue actions, IScriptFacts facts)
    {
        _actions = actions;
        _facts = facts;
    }

    /// <summary>Makes the engine over the closed action list.</summary>
    /// <param name="display">The Diagnostics screen the actions drive.</param>
    /// <param name="facts">The machine facts a script may read.</param>
    /// <param name="clock">The clock every action's wait is measured on.</param>
    /// <returns>The engine.</returns>
    public static ScriptEngine Create(IDiagnosticsDisplay display, IScriptFacts facts, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(clock);
        return new ScriptEngine(ActionCatalogue.Create(display, clock), facts);
    }

    /// <summary>Loads a script: all four gates, then the build.</summary>
    /// <param name="text">The script's text.</param>
    /// <returns>The built script.</returns>
    /// <exception cref="ScriptException">The script failed a gate; the message names the line, as in
    /// <c>Line 5: run must end with end.</c>.</exception>
    public ScriptProgram Load(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        YamlNode root;
        try
        {
            root = YamlReader.Read(text);
        }
        catch (YamlException reading)
        {
            throw new ScriptException(reading);
        }

        ScriptDocument script = ScriptShape.Read(root);
        IReadOnlyDictionary<CallStep, BoundCall> calls = ScriptMeaning.Check(script, _actions, _facts);
        ScriptRules.Check(script);
        return ScriptCompiler.Compile(script, calls, _facts);
    }
}
