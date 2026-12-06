// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>
/// Identifies the one application assembly — <c>Denice.Engine</c> — whose <c>Registration.Register</c> registers the
/// clock and calls the registration methods of the assemblies under it. Engine is the only assembly permitted to reach
/// into <c>Denice.Boundaries</c> (DN0040), into the core <c>Denice.CrossPlatform</c> assembly (DN0023), and into a
/// per-OS implementation assembly (DN0029), and then only from <c>Registration.Register</c>; it is also the assembly
/// whose internals the CLI and the test helpers may reach only through that one method call (DN0041). This is the
/// single owner of the name, mirroring <see cref="BoundaryAssembly"/>, <see cref="RuntimeAssembly"/>, and
/// <see cref="TestAssembly"/>, so a rename touches one place.
/// </summary>
internal static class EngineAssembly
{
    /// <summary>
    /// The exact assembly name of the engine — <c>Denice.Engine</c> — which is also its root namespace. The
    /// single owner of this value.
    /// </summary>
    internal const string Name = "Denice.Engine";
}
