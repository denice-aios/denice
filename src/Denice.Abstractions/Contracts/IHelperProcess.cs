// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>A running bundled helper.</summary>
public interface IHelperProcess : IDisposable
{
    /// <summary>Gets the helper's standard input.</summary>
    Stream Input { get; }

    /// <summary>Gets the helper's standard output.</summary>
    Stream Output { get; }

    /// <summary>Gets the exit code once the helper has exited; null while it runs.</summary>
    int? ExitCode { get; }

    /// <summary>Ends the helper; Dispose also ends it.</summary>
    void Kill();
}
