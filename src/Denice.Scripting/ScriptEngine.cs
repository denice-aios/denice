// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Scripting.Actions;
using Denice.Scripting.Run;
using Denice.Scripting.Script;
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

    private ScriptEngine(ActionCatalogue actions) => _actions = actions;

    /// <summary>
    /// Makes the engine over the closed action list. The actions, the facts a script reads and the clock their waits are
    /// measured on come from the service lookup where they are used.
    /// </summary>
    /// <returns>The engine.</returns>
    public static ScriptEngine Create() => new(ActionCatalogue.Create());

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
        IReadOnlyDictionary<CallStep, BoundCall> calls = ScriptMeaning.Check(script, _actions);
        ScriptRules.Check(script);
        return ScriptCompiler.Compile(script, calls);
    }

    /// <summary>
    /// Makes the engine over a given action list: the production list's actions (<see cref="ActionCatalogue.Actions"/>)
    /// with a test's own added, such as the native fixtures' <c>fixture.wait</c>, which only the test side has. Production
    /// code makes its engine with <see cref="Create()"/>.
    /// </summary>
    /// <param name="actions">The action list.</param>
    /// <returns>The engine.</returns>
    internal static ScriptEngine Create(ActionCatalogue actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return new(actions);
    }
}
