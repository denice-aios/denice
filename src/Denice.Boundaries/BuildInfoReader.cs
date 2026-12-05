// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Reflection;
using Denice.Abstractions.Contracts;

namespace Denice.Boundaries;

/// <summary>
/// The owned <see cref="IBuildInfo"/> — the single class that reads the running build's version, so it is the ONE place
/// the version-reflection reads are allowed (DN0028 exempts exactly this owner). It reads the three already-stamped
/// version attributes from a specific Denice assembly (this owner's own assembly), NEVER the ambient
/// <c>Assembly.GetEntryAssembly()</c> — under <c>dotnet test</c> the entry assembly is the test host, which reports
/// <c>dotnet</c> rather than Denice (build-version-behind-ibuildinfo). The values are computed and stamped one way by
/// the build's compute-version-once/stamp-every-build scheme, so this owner neither falls back nor recomputes: it only
/// reads, and fails loudly if an attribute is somehow absent rather than fabricating a placeholder
/// (implement-scan-decisions). It is <c>internal</c>, made only in its assembly's Register method, and handed out only
/// as its interface.
/// </summary>
internal sealed class BuildInfoReader : IBuildInfo
{
    private readonly string _semVer;
    private readonly string _assemblyVersion;
    private readonly string _fileVersion;

    /// <summary>
    /// Initializes a new instance of the <see cref="BuildInfoReader"/> class, reading the three stamped version
    /// attributes from this owner's Denice assembly (never the ambient entry assembly). Made only in the assembly's
    /// Register method.
    /// </summary>
    internal BuildInfoReader()
    {
        // A specific Denice assembly, resolved off this owner's own type — never Assembly.GetEntryAssembly(), which
        // under a test host resolves to dotnet rather than Denice.
        Assembly assembly = typeof(BuildInfoReader).Assembly;

        // Read only; the stamp scheme guarantees these are present, so a missing attribute is an impossible state
        // that fails loudly rather than falling back to or recomputing a version.
        _semVer = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? throw new InvalidOperationException(
                "The Denice assembly has no AssemblyInformationalVersionAttribute; the build did not stamp the version.");
        _assemblyVersion = assembly.GetName().Version?.ToString()
            ?? throw new InvalidOperationException(
                "The Denice assembly has no assembly version; the build did not stamp the version.");
        _fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version
            ?? throw new InvalidOperationException(
                "The Denice assembly has no AssemblyFileVersionAttribute; the build did not stamp the version.");
    }

    /// <inheritdoc />
    public string SemVer => _semVer;

    /// <inheritdoc />
    public string AssemblyVersion => _assemblyVersion;

    /// <inheritdoc />
    public string FileVersion => _fileVersion;
}
