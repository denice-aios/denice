// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>A helper process that never ran: it has already exited with code 0, and its standard streams are empty memory.</summary>
public sealed class ExitedHelperProcess : IHelperProcess
{
    private ExitedHelperProcess()
    {
    }

    /// <inheritdoc />
    public Stream Input { get; } = new MemoryStream();

    /// <inheritdoc />
    public Stream Output { get; } = new MemoryStream();

    /// <inheritdoc />
    public int? ExitCode => 0;

    /// <summary>Creates the helper.</summary>
    /// <returns>The helper process.</returns>
    public static IHelperProcess Create() => new ExitedHelperProcess();

    /// <inheritdoc />
    public void Kill()
    {
        // It has already exited.
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Input.Dispose();
        Output.Dispose();
    }
}
