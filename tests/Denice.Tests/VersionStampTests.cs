// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Denice.Abstractions.Contracts;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Verifies the build-version stamp (decisions 15-18): the scheme's shape and field ranges, and that every project in a
/// build carries the one shared version. The version is <c>MAJOR.MINOR.PATCH[-channel]+hash</c>, where PATCH is the git
/// height (the commits since eng/version.props set MAJOR.MINOR), plus 10000 on a local build. eng/compute-build-id.sh
/// computes it (eng/test-compute-build-id.sh tests the height itself); in CI the number comes from the commit's version
/// file and only the channel is the run's own.
/// </summary>
[SuppressMessage(
    "Denice.Architecture",
    "DN0011:RawPrimitiveOnlyInOwner",
    Justification = "This build-stamp-hygiene test reads arbitrary assembly version metadata via reflection (AssemblyName.Version and AssemblyInformationalVersionAttribute.InformationalVersion across the engine and test assemblies). DN0011 owns those reflection reads to IBuildInfo, which reports only the guard's own version, so it cannot express this cross-assembly consistency check. Tim approved this ordinary interim suppression on 2026-08-21 per the interim-suppression model (interim-suppression-model-and-ag0101-exec-test), monitored manually until the signed-exception system lands, when it migrates to a signed exception (issue #33).")]
public sealed class VersionStampTests
{
    /// <summary>The amount a local build adds to the height (eng/compute-build-id.sh).</summary>
    private const int LocalOffset = 10000;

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
    /// AssemblyVersion is <c>MAJOR.MINOR.PATCH.0</c>: the height is below 10000 and a local build adds 10000, so PATCH stays
    /// below 20000, inside the UInt16 range every part must fit. MAJOR/MINOR are not asserted here — their single source is
    /// eng/version.props.
    /// </summary>
    [Fact]
    public void AssemblyVersionFieldsAreWithinRange()
    {
        Version version = typeof(VersionStampTests).Assembly.GetName().Version!;
        Assert.InRange(version.Build, 0, (2 * LocalOffset) - 1);
        Assert.Equal(0, version.Revision);
    }

    /// <summary>
    /// The SemVer (informational) version is <c>MAJOR.MINOR.PATCH[-pre-release|-internal|-working|-merge-queue|-local|-pr-&lt;number&gt;]+&lt;hash&gt;[.dirty]</c>
    /// with a single <c>+</c> build metadata part (decisions 15-17); the prerelease label is the run's channel:
    /// <c>-pre-release</c> on a dev build, <c>-internal</c> on fast, <c>-working</c> on working, <c>-merge-queue</c> in a
    /// merge group, <c>-pr-&lt;number&gt;</c> on a pull-request build (pr-build-version-channel), <c>-local</c> on a local
    /// build, and is absent on a release. The hash is a short git hash (7+ hex, since <c>--short=7</c> is a minimum) or the
    /// local fallback. CI pull requests append the run and attempt to the PR number and, when the tested merge differs
    /// from the head, append <c>.tested-&lt;merge hash&gt;</c> to the metadata. The suffix <c>.dirty</c> marks a local build of uncommitted changes, in the build metadata only.
    /// </summary>
    [Fact]
    public void SemVerMatchesTheScheme()
    {
        Assert.Matches(
            @"^\d+\.\d+\.\d+(?:(-pre-release|-internal|-working|-merge-queue|-local|-pr-\d+)?\+([0-9a-f]{7,}|local)(\.dirty)?"
            + @"|-pr-[1-9]\d*\.[1-9]\d*\.[1-9]\d*\+[0-9a-f]{7,}(?:\.tested-[0-9a-f]{7})?)$",
            SemVer());
    }

    /// <summary>
    /// The two version forms describe the same build: the SemVer PATCH equals the numeric version's third part. A local
    /// build's PATCH is the height plus 10000, every other build's is the height (below 10000), and only a local build
    /// carries <c>.dirty</c>. This catches two forms stamped from different inputs (e.g. partial CI globals).
    /// </summary>
    [Fact]
    public void SemVerPatchMatchesTheAssemblyVersionAndTheChannel()
    {
        Version numeric = typeof(VersionStampTests).Assembly.GetName().Version!;
        string semVer = SemVer();
        string core = semVer.Split('+')[0];
        string[] parts = core.Split('-', 2)[0].Split('.');
        int patch = int.Parse(parts[2], provider: System.Globalization.CultureInfo.InvariantCulture);
        bool local = core.EndsWith("-local", StringComparison.Ordinal);

        Assert.Equal(numeric.Build, patch);
        Assert.Equal(local, patch >= LocalOffset);
        Assert.True(local || !semVer.EndsWith(".dirty", StringComparison.Ordinal), $"Only a local build is marked dirty: {semVer}");
    }

    private static string SemVer() =>
        typeof(VersionStampTests).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
}
