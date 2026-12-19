// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The service locator before anything starts it. This test process's one locator is started for tests before any test
/// runs, so each case runs in a fixture child process of its own (<see cref="FixtureChildProcess"/>), whose entry point
/// hands the case to <see cref="LocatorLife"/> before it starts the test lookup: getting a service says to call
/// <c>ServiceLookup.Start</c>; a test layer that falls through, for one flow or the whole process, needs production
/// started; production's answer cannot be read; and a test layer that fails what it does not fake needs no production.
/// </summary>
/// <param name="output">The test's output, which gets the child's log.</param>
public sealed class LocatorLifeTests(ITestOutputHelper output)
{
    /// <summary>Getting a service before the locator starts says to call <c>ServiceLookup.Start</c>.</summary>
    /// <returns>The child's run.</returns>
    [Fact]
    public Task Get_BeforeStart_SaysToCallStart() => RunAsync(LocatorLife.GetBeforeStart);

    /// <summary>A test layer that falls through needs production started.</summary>
    /// <returns>The child's run.</returns>
    [Fact]
    public Task ATestThatFallsThrough_NeedsProductionStarted() => RunAsync(LocatorLife.FallsThroughNeedsProduction);

    /// <summary>A test layer for the whole process that falls through needs production started.</summary>
    /// <returns>The child's run.</returns>
    [Fact]
    public Task ALayerForTheWholeProcess_CannotFallThroughBeforeProduction() => RunAsync(LocatorLife.WholeProcessFallsThroughNeedsProduction);

    /// <summary>Production's answer cannot be read before production starts.</summary>
    /// <returns>The child's run.</returns>
    [Fact]
    public Task Production_BeforeStart_IsRefused() => RunAsync(LocatorLife.ProductionBeforeStart);

    /// <summary>A test layer that fails what it does not fake needs no production.</summary>
    /// <returns>The child's run.</returns>
    [Fact]
    public Task ATestThatFailsWhatItDidNotFake_NeedsNoProduction() => RunAsync(LocatorLife.FailsWhatItDidNotFakeNeedsNoProduction);

    private async Task RunAsync(string scenario)
    {
        using TestLayer t = TestLookup.BeginReal();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "fixture-output", scenario);
        await FixtureChildProcess.RunToSuccessAsync(output, scenario, directory, [], static (_, _) => Task.CompletedTask).ConfigureAwait(false);
    }
}
