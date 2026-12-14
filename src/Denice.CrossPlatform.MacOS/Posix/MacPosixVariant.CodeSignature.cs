// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Posix;

/// <summary>
/// The code-signature half of the macOS POSIX variant: the Apple code signature of an app bundle or Mach-O executable.
/// <see cref="ICodeSigning"/>, the Security framework's owner in the native library, proves the signature intact the way
/// <c>codesign --verify --strict</c> does (which does not need the signer to chain to a trusted root, so Denice's
/// self-signed certificate passes it) and reads the leaf signing certificate; it is judged here against the pinned
/// fingerprints by the shared <see cref="CodeSignatureCheck"/>. Compiled only into the macOS project; the Linux variant
/// reports that Linux has no OS code signature.
/// </summary>
internal sealed partial class MacPosixVariant
{
    /// <inheritdoc />
    public CodeSignatureFormat CodeSignatureFormat => CodeSignatureFormat.AppleCodeSignature;

    /// <inheritdoc />
    public CodeSignatureCheck CheckCodeSignature(string path, IReadOnlyCollection<string> pinnedSignerSha256)
    {
        SignedCode signed = ServiceLookup.Get<ICodeSigning>().Read(path);
        return signed.Outcome switch
        {
            SignedCodeOutcome.NotAFileUrl => CodeSignatureCheck.Invalid(path, "the path could not be turned into a file URL"),
            SignedCodeOutcome.NotCode => CodeSignatureCheck.Invalid(path, $"it could not be opened as code (OSStatus {signed.Status})"),
            SignedCodeOutcome.NotSigned => CodeSignatureCheck.NotSigned(path),
            SignedCodeOutcome.NotIntact => CodeSignatureCheck.Invalid(path, $"its code signature is not intact (OSStatus {signed.Status})"),
            SignedCodeOutcome.NoSigningInformation => CodeSignatureCheck.Invalid(path, $"its signing information could not be read (OSStatus {signed.Status})"),
            SignedCodeOutcome.NoCertificate => CodeSignatureCheck.NoSigningCertificate(path),
            SignedCodeOutcome.Intact => CodeSignatureCheck.SignatureCheck(signed.LeafCertificate.Span, pinnedSignerSha256),
            _ => throw new ArgumentOutOfRangeException(nameof(path), signed.Outcome, "Unknown code-signature outcome."),
        };
    }
}
