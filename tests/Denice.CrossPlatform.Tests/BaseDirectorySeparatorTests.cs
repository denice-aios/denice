// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Acceptance #8 / Decision 5: the base-directory accessor always ends in a directory separator. The three inputs the
/// contract names are each pinned to their own fact: the REAL value read through
/// a layer over production (which mirrors <c>AppContext.BaseDirectory</c>, itself separator-terminated);
/// the fake seeded EXPLICITLY through <c>FakeEnvironment.Create</c>
/// with a value that lacks a trailing separator; and the fake on its DEFAULT path (no <c>baseDirectory</c> supplied, so
/// it falls back to the home directory — the shared harness case, <see cref="FakeEnvironment.ForHost"/>).
/// A fourth fact pins the SECOND half of Decision 5 — a seed that ALREADY ends in the separator is returned unchanged,
/// with exactly one separator and never doubled — so an unconditional-append implementation cannot pass.
/// The separator asserted against is the owned <see cref="IPlatformFileSystem.DirectorySeparator"/>, never a hardcoded
/// <c>/</c>, so the assertion is correct on macOS, Linux, and Windows. Seed values are runtime reads (never a
/// compile-time literal), so DN0035 stays clean. Each fact reads the owned separator and the seed on its own layer over
/// production.
/// </summary>
public sealed class BaseDirectorySeparatorTests
{
    // The owned separator, never a hardcoded '/', read through the test's layer.
    private static char Separator => ServiceLookup.Get<IPlatformFileSystem>().DirectorySeparator;

    // The seed is a runtime value (a real home read) with any trailing separator stripped — never a compile-time
    // literal, so DN0035 does not fire where it seeds the fake.
    private static string Seed => ServiceLookup.Get<IEnvironment>().GetHomeDirectory().TrimEnd(Separator);

    [Fact]
    public void RealBaseDirectory_EndsWithADirectorySeparator()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        char separator = Separator;
        string baseDirectory = ServiceLookup.Get<IEnvironment>().GetBaseDirectory();

        baseDirectory.Should().EndWith(
            separator.ToString(),
            "the real adapter mirrors AppContext.BaseDirectory, which always ends with a directory separator");
    }

    [Fact]
    public void FakeBaseDirectory_WhenSeededWithoutATrailingSeparator_AppendsExactlyOne()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        char separator = Separator;
        string seed = Seed;
        IEnvironment fake = FakeEnvironment.Create(seed, baseDirectory: seed);

        fake.GetBaseDirectory().Should().Be(
            seed + separator,
            "the fake appends the owned directory separator when the seeded base directory lacks one");
    }

    [Fact]
    public void FakeBaseDirectory_WhenSeededAlreadyTerminated_ReturnsItUnchangedWithExactlyOneSeparator()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        char separator = Separator;
        string seed = Seed;

        // The SECOND half of Decision 5: when the seed ALREADY ends in the owned separator, the fake returns it
        // unchanged — exactly one separator, never doubled ("//"). An unconditional-append implementation fails this.
        // This fact is GREEN before implementation and is a regression guard, not a RED forcing function: the fake
        // skeleton returns the seeded value verbatim, which for an already-terminated seed is already the required
        // answer, and it cannot be made RED because a throwing stub leaves _baseDirectory unread and fails the build
        // (S4487). Tim waived RED-first for this one fact — see contract Decision 6.
        IEnvironment fake = FakeEnvironment.Create(seed, baseDirectory: seed + separator);

        fake.GetBaseDirectory().Should().Be(
            seed + separator,
            "an already-terminated base directory is returned unchanged, with a single separator and no doubling");
    }

    [Fact]
    public void FakeBaseDirectory_OnTheDefaultHomeFallbackPath_EndsWithADirectorySeparator()
    {
        // The shared harness case: no baseDirectory supplied, so it falls back to the home directory
        // (FakeEnvironment.ForHost). That default value must be separator-terminated too.
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        char separator = Separator;
        IEnvironment fakeDefault = FakeEnvironment.ForHost();

        fakeDefault.GetBaseDirectory().Should().EndWith(
            separator.ToString(),
            "the harness default base directory falls back to the home directory and is still separator-terminated");
    }
}
