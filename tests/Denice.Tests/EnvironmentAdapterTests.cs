// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Exercises the real <c>EnvironmentAdapter</c>, owned in <c>Denice.CrossPlatform</c> and handed out by
/// <c>CrossPlatformAdapters</c> —
/// through the owned <see cref="IEnvironment"/> production registers, got from the lookup on a test layer that falls
/// through to production (<see cref="Unfaked.Production"/>) — the only sanctioned
/// door to the internal adapter — asserting each owned environment read returns the real host value.
/// </summary>
public sealed class EnvironmentAdapterTests
{
    [Fact]
    public void GetCurrentDirectory_ReturnsTheRealNonEmptyWorkingDirectory()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.False(string.IsNullOrWhiteSpace(ServiceLookup.Get<IEnvironment>().GetCurrentDirectory()));
    }

    [Fact]
    public void GetHomeDirectory_ReturnsTheRealNonEmptyHomeDirectory()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.False(string.IsNullOrWhiteSpace(ServiceLookup.Get<IEnvironment>().GetHomeDirectory()));
    }

    [Fact]
    public void GetEnvironmentVariable_ReadsAVariableThatIsSet()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        // PATH is present in every CI and local shell on macOS, Linux, and Windows (env-var names are
        // case-insensitive on Windows), so a real read must return a non-null value.
        Assert.NotNull(ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("PATH"));
    }

    [Fact]
    public void GetEnvironmentVariable_ReturnsNullForAnUnsetVariable()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.Null(ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_DEFINITELY_UNSET_VARIABLE_9F3A2B"));
    }

    [Fact]
    public void GetProcessPath_ReturnsTheRealNonEmptyProcessPath()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.False(string.IsNullOrWhiteSpace(ServiceLookup.Get<IEnvironment>().GetProcessPath()));
    }

    [Fact]
    public void GetProcessId_ReturnsThePositiveIdOfTheRunningProcess()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.True(ServiceLookup.Get<IEnvironment>().GetProcessId() > 0);
    }

    [Fact]
    public void FakeGetProcessId_ReturnsTheIdTheTestChose()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.Equal(4242, FakeEnvironment.Create(ServiceLookup.Get<IEnvironment>().GetHomeDirectory(), processId: 4242).GetProcessId());
    }

    // Note: IEnvironment.GetTempDirectory() has no test caller by design — AG-S5443 bans every call site of the
    // shared publicly-writable temp root, so EnvironmentAdapter.GetTempDirectory is deliberately left uncovered rather
    // than reached through a suppression.
    [Fact]
    public void GetProcessAndOsArchitecture_ReturnDefinedArchitectures()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.True(Enum.IsDefined(ServiceLookup.Get<IEnvironment>().GetProcessArchitecture()));
        Assert.True(Enum.IsDefined(ServiceLookup.Get<IEnvironment>().GetOSArchitecture()));
    }
}
