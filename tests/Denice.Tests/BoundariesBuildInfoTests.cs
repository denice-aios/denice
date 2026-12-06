// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Exercises the real <c>BuildInfoReader</c> in <c>Denice.Boundaries</c> — where the three adapters stay — through
/// the owned <see cref="IBuildInfo"/> production registers, got from the lookup on a test layer that falls through to
/// production (<see cref="Unfaked.Production"/>) — no fake exists by design, so these read the real
/// version attributes the build stamped onto the Denice assembly and assert they are present and well-formed.
/// </summary>
public sealed class BoundariesBuildInfoTests
{
    [Fact]
    public void SemVer_IsStampedAndNonEmpty()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.False(string.IsNullOrWhiteSpace(ServiceLookup.Get<IBuildInfo>().SemVer));
    }

    [Fact]
    public void AssemblyVersion_IsAParseableVersion()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.True(
            Version.TryParse(ServiceLookup.Get<IBuildInfo>().AssemblyVersion, out _),
            $"AssemblyVersion '{ServiceLookup.Get<IBuildInfo>().AssemblyVersion}' is not a parseable version.");
    }

    [Fact]
    public void FileVersion_IsAParseableVersion()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Assert.True(
            Version.TryParse(ServiceLookup.Get<IBuildInfo>().FileVersion, out _),
            $"FileVersion '{ServiceLookup.Get<IBuildInfo>().FileVersion}' is not a parseable version.");
    }
}
