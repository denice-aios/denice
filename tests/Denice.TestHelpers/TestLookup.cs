// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// The one way a test changes what the code under test gets from the service lookup: <see cref="Begin"/> puts a test
/// layer on top of production for the test's flow of work, the test fakes services on it (<see cref="TestLayer.Use{T}"/>,
/// <see cref="TestLayer.Shared{T}"/>, <see cref="TestLayer.Wrap{T}"/>), and disposing it puts everything back. Code under
/// test calls <c>ServiceLookup.Get</c> at the point of use, so it sees the fakes on its next call (Tim: "never store a
/// service. Only ever call Get and then use it ... That way we can swap a change at any time"). The decision named it
/// <c>Testing</c>; CA1724 refuses that name because it is also the namespace <c>Microsoft.Extensions.Time.Testing</c> the
/// fake clock comes from, so it is <c>TestLookup</c>.
/// </summary>
public static class TestLookup
{
    /// <summary>
    /// Begins a test layer for this test's flow of work. Production starts for the test process on the first call, with
    /// the same registrations the app runs.
    /// </summary>
    /// <param name="unfaked">What a service the test does not fake is: a failure by name, or production's.</param>
    /// <returns>The test layer; dispose it when the test ends.</returns>
    public static TestLayer Begin(Unfaked unfaked)
    {
        StartProduction();
        return new TestLayer(ServiceLookup.Process.Begin(fallsThrough: unfaked == Unfaked.Production));
    }

    /// <summary>
    /// Begins a test layer for the whole test process: what it fakes is seen by every flow of work in no test layer of its
    /// own, including threads the operating system starts (a native audio or render callback), which a
    /// <see cref="Begin"/> layer cannot reach. One at a time, so only a process that runs one scenario uses it (a fixture
    /// child process).
    /// </summary>
    /// <param name="unfaked">What a service the test does not fake is: a failure by name, or production's.</param>
    /// <returns>The test layer; dispose it when the scenario ends.</returns>
    public static TestLayer BeginForProcess(Unfaked unfaked)
    {
        StartProduction();
        return new TestLayer(ServiceLookup.Process.BeginForProcess(fallsThrough: unfaked == Unfaked.Production));
    }

    /// <summary>
    /// Starts production for this test process, once, with the app's own top registration method.
    /// </summary>
    internal static void StartProduction() => ServiceLookup.Process.StartForTests(Denice.Runtime.Registration.Register);
}
