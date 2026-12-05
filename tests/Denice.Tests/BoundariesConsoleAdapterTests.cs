// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Exercises the real <c>ConsoleAdapter</c> in <c>Denice.Boundaries</c> — where the three adapters stay — through
/// the owned <see cref="IConsole"/> production registers, got from the lookup on a test layer that falls through to
/// production (<see cref="Unfaked.Production"/>). <c>System.Console</c> is owned to this adapter and
/// DN0016 forbids <c>Console.SetOut</c> in a test, so the real console cannot be captured in-process; the observable
/// outcome asserted on the REAL adapter is therefore that each forward to
/// <c>System.Console.{Write,WriteLine,Error.Write,Error.WriteLine}</c> completes without throwing.
/// </summary>
public sealed class BoundariesConsoleAdapterTests
{
    [Fact]
    public void WriteAndWriteLine_ForwardToStandardOutputWithoutThrowing()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Exception? caught = Record.Exception(() =>
        {
            ServiceLookup.Get<IConsole>().Write("denice-boundaries-console-test ");
            ServiceLookup.Get<IConsole>().WriteLine("stdout line from BoundariesConsoleAdapterTests");
        });

        Assert.Null(caught);
    }

    [Fact]
    public void ErrorWriteAndErrorWriteLine_ForwardToStandardErrorWithoutThrowing()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Exception? caught = Record.Exception(() =>
        {
            ServiceLookup.Get<IConsole>().ErrorWrite("denice-boundaries-console-test ");
            ServiceLookup.Get<IConsole>().ErrorWriteLine("stderr line from BoundariesConsoleAdapterTests");
        });

        Assert.Null(caught);
    }
}
