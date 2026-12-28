// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Composition;
using Denice.Scripting.Actions;
using Denice.Scripting.Values;

namespace Denice.Scripting;

/// <summary>
/// Registers the script language's own services: the facts a script reads, from the status door, what its actions do
/// (showing a Diagnostics card, opening and closing Diagnostics, pausing), and the orb showings a script has asked for that
/// have not ended.
/// </summary>
public static class Registration
{
    /// <summary>Registers the services.</summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IScriptFacts>(_ => new StatusFacts());
        r.Shared<IDiagnosticsActions>(_ => new DiagnosticsActions());
        r.Shared<IPauseActions>(_ => new PauseActions());
        r.Shared<OrbShowings>(_ => new OrbShowings());
    }
}
