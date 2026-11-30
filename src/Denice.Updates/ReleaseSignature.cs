// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Sigstore;

namespace Denice.Updates;

/// <summary>
/// Checks a release's cosign signature over its <c>SHA256SUMS</c>, the way Tim decided (pkg-697310396f74 download-proof:
/// "the cosign bundle against the Sigstore public trust root, pinned to Denice's own release workflow identity (the same
/// identity CI checks)"; pkg-471f394bb261: "Use Sigstore"). The trust root ships inside Denice Runtime, so the check
/// never fetches trust material; it needs the signature's own transparency-log proof, which the bundle carries.
/// </summary>
internal static class ReleaseSignature
{
    /// <summary>The OIDC issuer of GitHub Actions, which signs Denice's releases keylessly.</summary>
    internal const string GitHubActionsIssuer = "https://token.actions.githubusercontent.com";

    /// <summary>The channel of an internal build, the pre-release part of its version (<c>0.1.200-internal+abc1234</c>).</summary>
    internal const string InternalChannel = "internal";

    /// <summary>The channel of a pre-release build (<c>0.1.200-pre-release+abc1234</c>).</summary>
    internal const string PreReleaseChannel = "pre-release";

    /// <summary>
    /// Denice's release workflow on any of the three branches that publish releases (fast: internal builds; dev:
    /// pre-releases; main: releases). Only the release list is checked against it: every release is checked against its
    /// own channel's branch (<see cref="WorkflowPatternFor"/>).
    /// </summary>
    internal const string AnyReleaseWorkflowPattern =
        @"^https://github\.com/denice-aios/denice/\.github/workflows/ci\.yml@refs/heads/(fast|dev|main)$";

    private const string WorkflowPatternStart = @"^https://github\.com/denice-aios/denice/\.github/workflows/ci\.yml@refs/heads/";

    private const string TrustedRootResource = "Denice.Updates.SigstoreTrustedRoot.json";

    private static readonly Lazy<TrustedRoot> TrustedRootValue = new(LoadTrustedRoot);

    /// <summary>
    /// Checks <paramref name="signed"/> against <paramref name="bundleJson"/> for Denice's release workflow on the branch
    /// <paramref name="identityPattern"/> names.
    /// </summary>
    /// <param name="signed">The signed bytes: a release's <c>SHA256SUMS</c>, or the release list.</param>
    /// <param name="bundleJson">Their cosign bundle.</param>
    /// <param name="identityPattern">The signer identity the signature must carry (<see cref="WorkflowPatternFor"/> or
    /// <see cref="AnyReleaseWorkflowPattern"/>).</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns><see langword="null"/> when the signature is Denice's; otherwise why it is not.</returns>
    internal static Task<string?> ProblemAsync(
        ReadOnlyMemory<byte> signed, string bundleJson, string identityPattern, CancellationToken ct) =>
        ProblemAsync(signed, bundleJson, identityPattern, GitHubActionsIssuer, ct);

    /// <summary>
    /// Checks <paramref name="artifact"/> against <paramref name="bundleJson"/> for the given signer identity.
    /// </summary>
    /// <param name="artifact">The signed bytes.</param>
    /// <param name="bundleJson">The Sigstore bundle.</param>
    /// <param name="identityPattern">The signer identity (certificate SAN) the signature must carry, as a pattern.</param>
    /// <param name="issuer">The OIDC issuer the signing certificate must name.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns><see langword="null"/> when the signature verifies; otherwise why it does not.</returns>
    internal static async Task<string?> ProblemAsync(
        ReadOnlyMemory<byte> artifact, string bundleJson, string identityPattern, string issuer, CancellationToken ct)
    {
        SigstoreBundle bundle;
        try
        {
            bundle = SigstoreBundle.Deserialize(bundleJson);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or ArgumentException)
        {
            return $"the cosign bundle cannot be read ({e.Message})";
        }

        var verifier = new SigstoreVerifier(new InMemoryTrustRootProvider(TrustedRootValue.Value));
        var policy = new VerificationPolicy
        {
            CertificateIdentity = new CertificateIdentity { SubjectAlternativeNamePattern = identityPattern, Issuer = issuer },
        };
        using var stream = new MemoryStream(artifact.ToArray(), writable: false);
        (bool success, _) = await verifier.TryVerifyStreamAsync(stream, bundle, policy, ct).ConfigureAwait(false);
        return success ? null : "the cosign signature is not a valid signature by Denice's release workflow";
    }

    /// <summary>
    /// The one branch whose release workflow may sign a release of this version (Tim, 2026-11-29: an internal build must
    /// be signed by the fast workflow, a pre-release by dev, and a stable release by main), the same rule
    /// eng/install/install.sh applies. A version of any other channel (a pull request or working build) is never a
    /// release, so it has none.
    /// </summary>
    /// <param name="version">The release's version, e.g. <c>0.1.200-internal+abc1234</c>.</param>
    /// <returns>The signer identity pattern, or <see langword="null"/> when the version is on no release channel.</returns>
    internal static string? WorkflowPatternFor(string version)
    {
        string? branch = DeniceVersion.Parse(version)?.Channel switch
        {
            InternalChannel => "fast",
            PreReleaseChannel => "dev",
            "" => "main",
            _ => null,
        };
        return branch is null ? null : WorkflowPatternStart + branch + "$";
    }

    private static TrustedRoot LoadTrustedRoot()
    {
        using Stream resource = typeof(ReleaseSignature).Assembly.GetManifestResourceStream(TrustedRootResource)
            ?? throw new InvalidOperationException($"Denice Runtime is missing its embedded {TrustedRootResource}.");
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return TrustedRoot.Deserialize(System.Text.Encoding.UTF8.GetString(bytes.ToArray()));
    }
}
