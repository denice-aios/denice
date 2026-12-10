// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>
/// The real environment with the per-user data folder pointed at the test run's home (test-run-home; Tim approved
/// 2026-12-10): it answers exactly what the user data folder is built from, the home folder and the one variable the
/// platform's <see cref="UserDataFolder"/> names (<c>LOCALAPPDATA</c> on Windows), from the test-run home, and passes
/// every other question to the real environment. A real layer (<see cref="TestLookup.BeginReal"/>,
/// <see cref="TestLookup.BeginForProcess(Unfaked, string)"/>) wraps the real environment with it, so its settings providers
/// work as in production but on the test run's files, never the developer's.
/// </summary>
internal sealed class RunHomeEnvironment : IEnvironment
{
    private readonly IEnvironment real;
    private readonly string home;
    private readonly string? variable;

    private RunHomeEnvironment(IEnvironment real, string home, string? variable)
    {
        this.real = real;
        this.home = home;
        this.variable = variable;
    }

    /// <inheritdoc />
    public string GetCurrentDirectory() => real.GetCurrentDirectory();

    /// <inheritdoc />
    public string GetHomeDirectory() => home;

    /// <inheritdoc />
    public string? GetEnvironmentVariable(string name) =>
        string.Equals(name, variable, StringComparison.Ordinal) ? home : real.GetEnvironmentVariable(name);

    /// <inheritdoc />
    public string? GetProcessPath() => real.GetProcessPath();

    /// <inheritdoc />
    public int GetProcessId() => real.GetProcessId();

    /// <inheritdoc />
    /// <remarks>The real host's temp root, read through <see cref="RealHost"/>, the one owner allowed to read it.</remarks>
    public string GetTempDirectory() => RealHost.Values.Temp;

    /// <inheritdoc />
    public string GetBaseDirectory() => real.GetBaseDirectory();

    /// <inheritdoc />
    public Architecture GetProcessArchitecture() => real.GetProcessArchitecture();

    /// <inheritdoc />
    public Architecture GetOSArchitecture() => real.GetOSArchitecture();

    /// <inheritdoc />
    [DoesNotReturn]
    public void FailFast(string message)
    {
        real.FailFast(message);
        throw new InvalidOperationException("The environment did not end the process: " + message);
    }

    /// <summary>Wraps the real environment so the user data folder is built from the test-run home.</summary>
    /// <param name="real">The real environment.</param>
    /// <param name="home">The test-run home.</param>
    /// <param name="variable">The variable the platform's user data folder is built from, or <see langword="null"/> when
    /// it is built from the home folder.</param>
    /// <returns>The wrapped environment.</returns>
    internal static IEnvironment Create(IEnvironment real, string home, string? variable) => new RunHomeEnvironment(real, home, variable);
}
