// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Boundaries;

/// <summary>
/// Registers the boundary services this assembly owns: the console and the build's stamped version.
/// </summary>
internal static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IConsole>(_ => new ConsoleAdapter());
        r.Shared<IBuildInfo>(_ => new BuildInfoReader());
    }
}
