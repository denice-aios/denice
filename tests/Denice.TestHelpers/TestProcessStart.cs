// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.TestHelpers;

/// <summary>What <see cref="TestProcess.Start"/> starts: an executable with its arguments, never through a shell.</summary>
/// <param name="Executable">The executable's path, or a name found on PATH.</param>
/// <param name="Arguments">Its arguments, passed as they are.</param>
/// <param name="RemovedEnvironment">The inherited environment variables the process must not see.</param>
/// <param name="RedirectInput">Whether the test writes the process's standard input; otherwise it inherits the test host's.</param>
/// <param name="RedirectOutput">Whether the test reads the process's standard output; otherwise it goes to the test host's.</param>
/// <param name="RedirectError">Whether the test reads the process's standard error; otherwise it goes to the test host's.</param>
public sealed record TestProcessStart(
    string Executable,
    IReadOnlyList<string> Arguments,
    IReadOnlyCollection<string> RemovedEnvironment,
    bool RedirectInput,
    bool RedirectOutput,
    bool RedirectError)
{
    /// <summary>Gets the environment variables the process sees in addition to, or in place of, the inherited ones.</summary>
    public IReadOnlyDictionary<string, string> AddedEnvironment { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}
