// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Composition;
using Denice.Scripting.Values;

namespace Denice.Scripting;

/// <summary>Registers the script language's own services: the facts a script reads, from the status door.</summary>
internal static class Registration
{
    /// <summary>Registers the services.</summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IScriptFacts>(_ => new StatusFacts());
    }
}
