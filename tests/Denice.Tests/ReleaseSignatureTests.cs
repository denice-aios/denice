// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The cosign check against a genuine keyless Sigstore signature: cosign's own v3.1.3 release signs
/// <c>cosign_checksums.txt</c> (identity <c>keyless@projectsigstore.iam.gserviceaccount.com</c>, issuer
/// <c>https://accounts.google.com</c>). With that identity pinned the signature verifies against the trust root shipped in
/// Denice Runtime; with Denice's own workflow identity pinned, or a single byte changed, it does not.
/// </summary>
public sealed class ReleaseSignatureTests
{
    private const string CosignIdentity = "^keyless@projectsigstore\\.iam\\.gserviceaccount\\.com$";
    private const string GoogleIssuer = "https://accounts.google.com";
    private const string Workflow = "https://github.com/denice-aios/denice/.github/workflows/ci.yml@refs/heads/";

    private byte[] artifact = null!;
    private string bundle = null!;

    [Fact]
    public async Task AGenuineSignature_WithItsSignerPinned_Verifies()
    {
        using TestLayer t = Load();
        string? problem = await ReleaseSignature.ProblemAsync(artifact, bundle, CosignIdentity, GoogleIssuer, CancellationToken.None);

        problem.Should().BeNull();
    }

    [Fact]
    public async Task AGenuineSignature_ByAnotherSigner_IsNotDenices()
    {
        using TestLayer t = Load();
        string? problem = await ReleaseSignature.ProblemAsync(artifact, bundle, ReleaseSignature.AnyReleaseWorkflowPattern, CancellationToken.None);

        problem.Should().Contain("not a valid signature by Denice's release workflow");
    }

    [Fact]
    public async Task TheRightSigner_WithTheWrongIssuer_IsRefused()
    {
        using TestLayer t = Load();
        string? problem = await ReleaseSignature.ProblemAsync(
            artifact, bundle, CosignIdentity, ReleaseSignature.GitHubActionsIssuer, CancellationToken.None);

        problem.Should().NotBeNull();
    }

    [Fact]
    public async Task OneChangedByte_IsRefused()
    {
        using TestLayer t = Load();
        byte[] changed = (byte[])artifact.Clone();
        changed[10] ^= 1;

        string? problem = await ReleaseSignature.ProblemAsync(changed, bundle, CosignIdentity, GoogleIssuer, CancellationToken.None);

        problem.Should().NotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    public async Task AnUnreadableBundle_IsRefusedWithoutThrowing(string unreadable)
    {
        using TestLayer t = Load();
        string? problem = await ReleaseSignature.ProblemAsync(artifact, unreadable, CosignIdentity, GoogleIssuer, CancellationToken.None);

        problem.Should().NotBeNull();
    }

    [Fact]
    public void TheReleaseList_MayBeSignedByTheReleaseWorkflowOnFastDevOrMainOnly()
    {
        var pattern = Pattern(ReleaseSignature.AnyReleaseWorkflowPattern);

        pattern.IsMatch(Workflow + "fast").Should().BeTrue();
        pattern.IsMatch(Workflow + "dev").Should().BeTrue();
        pattern.IsMatch(Workflow + "main").Should().BeTrue();
        pattern.IsMatch(Workflow + "working").Should().BeFalse();
        pattern.IsMatch("https://github.com/denice-aios/denice/.github/workflows/ci.yml@refs/pull/2/merge").Should().BeFalse();
        pattern.IsMatch("https://github.com/someone/denice/.github/workflows/ci.yml@refs/heads/main").Should().BeFalse();
        Encoding.UTF8.GetByteCount(ReleaseSignature.GitHubActionsIssuer).Should().BePositive();
    }

    [Theory]
    [InlineData("0.1.200-internal+abc1234", "fast")]
    [InlineData("0.1.200-pre-release+abc1234", "dev")]
    [InlineData("0.1.200+abc1234", "main")]
    public void EachReleaseChannel_IsSignedByExactlyOneBranch(string version, string branch)
    {
        var pattern = Pattern(ReleaseSignature.WorkflowPatternFor(version)!);

        foreach (string other in new[] { "fast", "dev", "main", "working" })
        {
            pattern.IsMatch(Workflow + other).Should().Be(string.Equals(other, branch, StringComparison.Ordinal), other);
        }
    }

    [Theory]
    [InlineData("0.1.200-working+abc1234")]
    [InlineData("0.1.200-pr-22+abc1234")]
    [InlineData("not a version")]
    public void AVersionOnNoReleaseChannel_HasNoSigner(string version) =>
        ReleaseSignature.WorkflowPatternFor(version).Should().BeNull();

    private static System.Text.RegularExpressions.Regex Pattern(string pattern) =>
        new(pattern, System.Text.RegularExpressions.RegexOptions.ExplicitCapture | System.Text.RegularExpressions.RegexOptions.NonBacktracking, System.Text.RegularExpressions.Regex.InfiniteMatchTimeout);

    // The test's layer over the real services, with the fixture files read through them.
    private TestLayer Load()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        string fixtures = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "Fixtures", "Sigstore");
        IFileReader reader = ServiceLookup.Get<IFileReader>();
        artifact = reader.ReadAllBytes(Path.Combine(fixtures, "cosign_checksums.txt"));
        bundle = reader.ReadAllText(Path.Combine(fixtures, "cosign_checksums.txt.sigstore.json"));
        return t;
    }
}
