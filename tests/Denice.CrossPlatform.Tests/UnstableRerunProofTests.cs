// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// THROWAWAY (never merged): proves eng/rerun-unstable-tests.py on live CI legs. Each test fails with its cause's
/// signature on its first attempt in a test output folder and passes when rerun there (a marker file beside the test
/// assembly, which a fresh CI checkout or payload does not have).
/// </summary>
public sealed class UnstableRerunProofTests
{
    private const string Signature = "PROOF-SIGNATURE: the first attempt of the rerun proof";

    [Fact]
    [Unstable("rerun proof (throwaway)", "https://github.com/denice-aios/denice/pull/276", Signature)]
    public void FailsWithItsSignatureFirstAndPassesWhenRerun() => FailFirst("hosted");

    [Fact]
    [Trait("Category", "GpuHardware")]
    [Unstable("rerun proof (throwaway)", "https://github.com/denice-aios/denice/pull/276", Signature)]
    public void FailsWithItsSignatureFirstAndPassesWhenRerunOnTheGpu() => FailFirst("gpu");

    [Fact]
    [Unstable("rerun proof (throwaway)", "https://github.com/denice-aios/denice/pull/276", Signature)]
    public void FailsWithoutItsSignature() => Assert.Fail("A failure whose output does not carry its cause's signature.");

    private static void FailFirst(string name)
    {
        using TestLayer t = TestLookup.BeginReal();
        string marker = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "unstable-rerun-proof-" + name);
        if (ServiceLookup.Get<IFileReader>().Exists(marker))
        {
            return;
        }

        ServiceLookup.Get<IFileWriter>().WriteAllText(marker, "first attempt");
        Assert.Fail(Signature + " (" + name + ")");
    }
}
