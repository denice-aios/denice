// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;

namespace Denice.Boundaries;

/// <summary>
/// The owned <see cref="IConsole"/> adapter. It is the single class that implements the console seam, so it is the ONE
/// place the raw <c>System.Console</c> members are allowed (DN0016 exempts exactly this owner class in
/// <c>Denice.Boundaries</c>); every other type writes and reads the console through <see cref="IConsole"/> got from the
/// lookup, so console output is captured in tests instead of hitting the real streams. It follows the shape of
/// <c>System.Console</c> (iconsole-mirrors-console). Nothing below Boundaries consumes the console, so the owner stays
/// here (owners-live-at-lowest-consumer). It is <c>internal</c>, made only in its assembly's Register method, and
/// handed out only as its interface.
/// </summary>
internal sealed class ConsoleAdapter : IConsole
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ConsoleAdapter"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal ConsoleAdapter()
    {
    }

    /// <inheritdoc />
    public void Write(string text) => Console.Write(text);

    /// <inheritdoc />
    public void WriteLine(string text) => Console.WriteLine(text);

    /// <inheritdoc />
    public void ErrorWrite(string text) => Console.Error.Write(text);

    /// <inheritdoc />
    public void ErrorWriteLine(string text) => Console.Error.WriteLine(text);

    /// <inheritdoc />
    public Task<string> ReadToEndAsync(CancellationToken ct) => Console.In.ReadToEndAsync(ct);
}
