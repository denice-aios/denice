// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>What <see cref="ICodeSigning.Read"/> found for one path.</summary>
/// <param name="Outcome">The outcome.</param>
/// <param name="Status">The failing OSStatus, for the outcomes that carry one; otherwise zero.</param>
/// <param name="LeafCertificate">The DER bytes of the leaf signing certificate when <paramref name="Outcome"/> is
/// <see cref="SignedCodeOutcome.Intact"/>; otherwise empty.</param>
public sealed record SignedCode(SignedCodeOutcome Outcome, int Status, ReadOnlyMemory<byte> LeafCertificate);
