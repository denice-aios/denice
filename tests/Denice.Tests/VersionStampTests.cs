// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Denice.Abstractions.Contracts;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Verifies the build-version stamp (decisions 15-18): the scheme's shape and field ranges, and that every
/// project in a build carries the one shared id. The cross-CI-job hard fail (decision 25) is a CI step, not here.
/// In CI the number (Day, Time, combined, hash) comes from the commit's version file, made once by the commit's first
/// run, and only the channel is the run's own; eng/test-compute-build-id.sh tests that a second run of the same commit
/// gets the same number with a different channel.
/// </summary>
[SuppressMessage(
    "Denice.Architecture",
    "DN0011:RawPrimitiveOnlyInOwner",
    Justification = "This build-stamp-hygiene test reads arbitrary assembly version metadata via reflection (AssemblyName.Version and AssemblyInformationalVersionAttribute.InformationalVersion across the engine and test assemblies). DN0011 owns those reflection reads to IBuildInfo, which reports only the guard's own version, so it cannot express this cross-assembly consistency check. Tim approved this ordinary interim suppression on 2026-08-21 per the interim-suppression model (interim-suppression-model-and-ag0101-exec-test), monitored manually until the signed-exception system lands, when it migrates to a signed exception (issue #33).")]
public sealed class VersionStampTests
{
    /// <summary>
    /// The Engine and the test project are separate projects; within one build they must carry the same stamped
    /// version (AssemblyVersion and SemVer). A per-project override would diverge here.
    /// </summary>
    [Fact]
    public void EveryProjectInThisBuildCarriesTheSameVersion()
    {
        Assembly engine = typeof(IConsole).Assembly;
        Assembly tests = typeof(VersionStampTests).Assembly;
        Assert.NotNull(engine.GetName().Version);
        Assert.Equal(engine.GetName().Version, tests.GetName().Version);
        Assert.Equal(
            engine.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            tests.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
    }

    /// <summary>
    /// AssemblyVersion is <c>MAJOR.MINOR.Day.Time</c>; the computed Day/Time fields must sit inside the UInt16
    /// range, and Time is <c>floor(seconds-since-midnight / 2)</c> so it never exceeds 43199 (decision 15).
    /// MAJOR/MINOR are not asserted here — their single source is eng/version.props.
    /// </summary>
    [Fact]
    public void AssemblyVersionFieldsAreWithinRange()
    {
        Version version = typeof(VersionStampTests).Assembly.GetName().Version!;
        Assert.InRange(version.Build, 0, 65535);
        Assert.InRange(version.Revision, 0, 43199);
    }

    /// <summary>
    /// The SemVer (informational) version is <c>MAJOR.MINOR.&lt;Day*43200+Time&gt;[-pre-release|-internal|-working|-merge-queue|-pr-&lt;number&gt;]+&lt;hash&gt;</c>
    /// with a single <c>+hash</c> segment (decisions 15-17); the prerelease label is the run's channel: <c>-pre-release</c>
    /// on a dev build, <c>-internal</c> on fast, <c>-working</c> on working, <c>-merge-queue</c> in a merge group or
    /// <c>-pr-&lt;number&gt;</c> on a pull-request build (pr-build-version-channel), and is absent on a release;
    /// the hash is a short git hash (7+ hex, since <c>--short=7</c> is a minimum) or the local fallback.
    /// </summary>
    [Fact]
    public void SemVerMatchesTheScheme()
    {
        string semVer = typeof(VersionStampTests).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Matches(@"^\d+\.\d+\.\d+(-pre-release|-internal|-working|-merge-queue|-pr-\d+)?\+([0-9a-f]{7,}|local)$", semVer);
    }

    /// <summary>
    /// The two version forms must describe the same build: the SemVer third field equals
    /// <c>Day*43200 + Time</c> from the numeric version (decision 15). This catches a mismatch where the two
    /// forms were stamped from different inputs (e.g. partial CI globals).
    /// </summary>
    [Fact]
    public void SemVerCombinedEqualsDayTimesBaseplusTime()
    {
        Assembly assembly = typeof(VersionStampTests).Assembly;
        Version numeric = assembly.GetName().Version!;
        string semVer = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        // SemVer third field is the number after "MAJOR.MINOR." and before any "-pre-release" or "+hash".
        string third = semVer.Split('+')[0].Split('-')[0];
        long combined = long.Parse(
            third.AsSpan(third.LastIndexOf('.') + 1),
            provider: System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(((long)numeric.Build * 43200) + numeric.Revision, combined);
    }
}
