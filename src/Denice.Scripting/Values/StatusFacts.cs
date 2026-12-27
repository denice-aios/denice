// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Scripting.Values;

/// <summary>
/// The facts a diagnostics script may read by name: the parts on the status door's closed list (<see cref="IStatus"/>),
/// each read as <c>up</c> or <c>down</c>, or Unknown with the reason before the part's first report (status engineering
/// design, S5: "the fact list becomes the status names"). A script compares one with a plain word:
/// <c>{ equal: [ { fact: webengine.graphics }, up ] }</c>. <c>system.degraded</c> reads <c>true</c> while any part is
/// Down: read straight from the door (<see cref="IStatus.AnyDown"/>), the same answer the orb draws, never kept here.
/// </summary>
internal sealed class StatusFacts : IScriptFacts
{
    /// <summary>The fact that reads whether Denice is Degraded: any part Down.</summary>
    internal const string SystemDegraded = "system.degraded";

    /// <summary>
    /// Initializes a new instance of the <see cref="StatusFacts"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal StatusFacts()
    {
    }

    /// <inheritdoc />
    public bool Knows(string name) => string.Equals(name, SystemDegraded, StringComparison.Ordinal) || IStatus.Parts.Contains(name, StringComparer.Ordinal);

    /// <inheritdoc />
    public FactReading Read(string name)
    {
        if (string.Equals(name, SystemDegraded, StringComparison.Ordinal))
        {
            return FactReading.Known(ScriptValue.Truth(ServiceLookup.Get<IStatus>().AnyDown));
        }

        MachineFact<PartState> part = ServiceLookup.Get<IStatus>().Read(name);
        return part.State == MachineFactState.Known
            ? FactReading.Known(ScriptValue.Text(IStatus.Word(part.Value)))
            : FactReading.Unknown(part.Reason!);
    }
}
