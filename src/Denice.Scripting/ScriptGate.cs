// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Scripting;

/// <summary>
/// The four gates a script passes, in order, before it is built and run. A script that fails one never starts; the
/// error names the line.
/// </summary>
public enum ScriptGate
{
    /// <summary>Gate 1: the text is Denice's strict YAML (Denice.Yaml).</summary>
    Reading,

    /// <summary>Gate 2: the YAML has the language's shape: <c>language</c>, <c>run</c>, and known commands and values.</summary>
    Shape,

    /// <summary>Gate 3: every action, argument, fact and variable means something here.</summary>
    Meaning,

    /// <summary>Gate 4: the language's rules hold, such as <c>run</c> ending with <c>end</c>.</summary>
    Rules,
}
