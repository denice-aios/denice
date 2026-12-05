// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace Denice.Tests;

/// <summary>
/// Proves which CPU architecture the test process is actually executing as (decision intel-mac-via-rosetta,
/// contract item 8 / Acceptance 6). Building the osx-x64 binary does NOT make the tests run as x64 — only
/// launching the x64 .NET under Rosetta does. This test PRINTS the process architecture (read through the owned
/// <see cref="IEnvironment.GetProcessArchitecture"/>) so the Rosetta CI leg's log shows <c>ProcessArchitecture=X64</c>,
/// and ASSERTS it: membership always, and an exact match when the leg pins the expectation via
/// <c>DENICE_EXPECT_ARCH</c> (the Rosetta step sets X64, so a leg that silently fell back to arm64 fails the test
/// instead of quietly passing). It runs on production's services (<see cref="Unfaked.Production"/>) so the architecture,
/// the env-var read, and the stdout write all hit the real host.
/// </summary>
public sealed class ProcessArchitectureTests
{
    private readonly ITestOutputHelper output;

    public ProcessArchitectureTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void ProcessArchitectureIsReportedAndAsserted()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Architecture process = ServiceLookup.Get<IEnvironment>().GetProcessArchitecture();
        Architecture os = ServiceLookup.Get<IEnvironment>().GetOSArchitecture();

        // Printed to both the xUnit sink and real stdout (production's console) so the leg log shows it under
        // `-l "console;verbosity=detailed"`.
        string line = $"ProcessArchitecture={process}";
        this.output.WriteLine(line);
        this.output.WriteLine($"OSArchitecture={os}");
        ServiceLookup.Get<IConsole>().WriteLine(line);
        ServiceLookup.Get<IConsole>().WriteLine($"OSArchitecture={os}");

        // Membership teeth: we only ever build/test the two 64-bit RIDs; anything else (e.g. X86) is a real bug.
        Assert.True(
            process is Architecture.X64 or Architecture.Arm64,
            $"Unexpected ProcessArchitecture '{process}' — expected X64 (Intel/Rosetta leg) or Arm64 (native leg).");
        Assert.Equal(8, IntPtr.Size);

        // Exact teeth when a leg pins its expectation. The osx-x64 Rosetta leg sets DENICE_EXPECT_ARCH=X64,
        // so a run that did not actually land on x64 FAILS here rather than passing on a log grep alone.
        string? expected = ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_EXPECT_ARCH");
        if (!string.IsNullOrWhiteSpace(expected))
        {
            Assert.True(
                Enum.TryParse(expected, ignoreCase: true, out Architecture want),
                $"DENICE_EXPECT_ARCH='{expected}' is not a valid Architecture name.");
            Assert.Equal(want, process);
        }
    }

    /// <summary>
    /// Proves the default fake environment a test puts on its layer, <see cref="FakeEnvironment.ForHost"/>, reports the
    /// REAL host CPU architecture — sourced once from production's environment — rather than the hardcoded
    /// <c>Architecture.X64</c> the fake used to default to. The rest of the fake environment stays controlled; only the
    /// two architecture values are delegated to the real host.
    /// </summary>
    [Fact]
    public void FakeDefaultEnvironmentReportsRealHostArchitecture()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Fail).Use(FakeEnvironment.ForHost());
        IEnvironment real = ServiceLookup.Process.Production<IEnvironment>();
        IEnvironment fake = ServiceLookup.Get<IEnvironment>();

        Assert.Equal(real.GetProcessArchitecture(), fake.GetProcessArchitecture());
        Assert.Equal(real.GetOSArchitecture(), fake.GetOSArchitecture());
    }

    /// <summary>
    /// Proves the architecture stays overridable: a test that substitutes its own <see cref="FakeEnvironment"/> through
    /// the test layer's <c>Use</c> reports the simulated architecture, which wins over the real-host default.
    /// </summary>
    [Fact]
    public void FakeEnvironmentArchitectureOverrideWins()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Fail);
        IEnvironment realEnvironment = ServiceLookup.Process.Production<IEnvironment>();
        Architecture host = realEnvironment.GetProcessArchitecture();
        Architecture simulated = host == Architecture.Arm64 ? Architecture.X64 : Architecture.Arm64;
        Assert.NotEqual(host, simulated);

        t.Use(FakeEnvironment.Create(
            realEnvironment.GetHomeDirectory(),
            processArchitecture: simulated,
            osArchitecture: simulated));
        IEnvironment fake = ServiceLookup.Get<IEnvironment>();

        Assert.Equal(simulated, fake.GetProcessArchitecture());
        Assert.Equal(simulated, fake.GetOSArchitecture());
    }
}
