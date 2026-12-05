// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using Denice.Scripting.Values;

namespace Denice.Tests;

/// <summary>
/// The facts the script tests read: <c>os.type</c> is macos, <c>cores</c> is 8, <c>gpus</c> lists a hardware and a
/// software GPU, and <c>missing</c> is Unknown. The real fact names wait for the approved fact list; these only show the
/// language's shape.
/// </summary>
public sealed class TestScriptFacts : IScriptFacts
{
    /// <summary>Why <c>missing</c> has no value.</summary>
    internal const string MissingReason = "The OS does not report it.";

    private static readonly FrozenDictionary<string, FactReading> Facts = new Dictionary<string, FactReading>(StringComparer.Ordinal)
    {
        ["os.type"] = FactReading.Known(ScriptValue.Text("macos")),
        ["cores"] = FactReading.Known(ScriptValue.Number(8)),
        ["gpus"] = FactReading.Known(ScriptValue.List([Gpu("Apple M2", software: false), Gpu("llvmpipe", software: true)])),
        ["missing"] = FactReading.Unknown(MissingReason),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool Knows(string name) => Facts.ContainsKey(name);

    /// <inheritdoc />
    public FactReading Read(string name) => Facts[name];

    private static ScriptValue Gpu(string name, bool software) => ScriptValue.Record(new Dictionary<string, ScriptValue>(StringComparer.Ordinal)
    {
        ["name"] = ScriptValue.Text(name),
        ["software"] = ScriptValue.Truth(software),
    });
}
