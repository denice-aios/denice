// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Composition;

/// <summary>
/// Thrown when services cannot be built. It names every problem, each with the chain of services that needed it, for
/// example <c>IWin32Window: not registered (needed by IWindowsWindowFactory &lt;- IPlatformDesktop &lt;- ISystemServices)</c>.
/// </summary>
public sealed class ServiceRegistrationException : Exception
{
    private const string Heading = "Services could not be built:";

    /// <summary>
    /// Initializes a new instance of the <see cref="ServiceRegistrationException"/> class with no problems named.
    /// </summary>
    public ServiceRegistrationException()
        : this([], null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ServiceRegistrationException"/> class with one problem.
    /// </summary>
    /// <param name="message">The problem.</param>
    public ServiceRegistrationException(string message)
        : this(message, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ServiceRegistrationException"/> class with one problem and its cause.
    /// </summary>
    /// <param name="message">The problem.</param>
    /// <param name="innerException">The exception that caused it, if any.</param>
    public ServiceRegistrationException(string message, Exception? innerException)
        : this([message], innerException)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ServiceRegistrationException"/> class naming every problem.
    /// </summary>
    /// <param name="problems">Every problem, in the order found.</param>
    /// <param name="innerException">The exception that caused them, if any.</param>
    internal ServiceRegistrationException(IReadOnlyList<string> problems, Exception? innerException)
        : base(Describe(problems), innerException) => Problems = problems;

    /// <summary>
    /// Gets every problem, in the order found.
    /// </summary>
    public IReadOnlyList<string> Problems { get; }

    private static string Describe(IReadOnlyList<string> problems) =>
        Heading + string.Concat(Lines(problems));

    private static IEnumerable<string> Lines(IReadOnlyList<string> problems)
    {
        foreach (string problem in problems)
        {
            yield return "\n  - " + problem;
        }
    }
}
