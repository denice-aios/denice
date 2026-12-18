// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;

namespace Denice.CrossPlatform.Windows;

/// <summary>
/// The code-signature fragment of the Windows file system: the Authenticode signature of a PE file. The Authenticode
/// owner in the native library (<see cref="IAuthenticode"/>) checks it with <c>WinVerifyTrust</c> (generic verify v2, no
/// UI, no revocation, no network) and reads the signer's leaf certificate when the file digest and the signature itself
/// have verified (a zero result, or <c>CERT_E_UNTRUSTEDROOT</c>/<c>CERT_E_CHAINING</c>); that certificate is judged here
/// against the pinned fingerprints by the shared <see cref="CodeSignatureCheck"/>. So Denice's self-signed certificate,
/// which never chains to a trusted root, passes when pinned, and a bad digest, a missing signature or a different signer
/// fails.
/// </summary>
internal sealed partial class WindowsFileSystem
{
    // TRUST_E_NOSIGNATURE: the file is not signed.
    private const int NoSignature = unchecked((int)0x800B0100);

    // TRUST_E_SUBJECT_FORM_UNKNOWN: the file is not a form Authenticode can sign.
    private const int SubjectFormUnknown = unchecked((int)0x800B0003);

    // TRUST_E_PROVIDER_UNKNOWN: no trust provider knows the file's form.
    private const int ProviderUnknown = unchecked((int)0x800B0001);

    /// <inheritdoc />
    public CodeSignatureFormat CodeSignatureFormat => CodeSignatureFormat.Authenticode;

    /// <inheritdoc />
    public CodeSignatureCheck CheckCodeSignature(string path, IReadOnlyCollection<string> pinnedSignerSha256)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        CodeSignatureCheck.RequireWellFormed(pinnedSignerSha256);
        return JudgeAuthenticode(path, ServiceLookup.Get<IAuthenticode>().Verify(path), pinnedSignerSha256);
    }

    // The documented reading of a WinVerifyTrust result: TRUST_E_NOSIGNATURE means "not signed" only when the last
    // error agrees (no signature, an unsignable form, or no provider for it) — otherwise, for example for a missing
    // file, the file could not be checked at all.
    private static CodeSignatureCheck JudgeAuthenticode(
        string path, AuthenticodeVerification verification, IReadOnlyCollection<string> pinned)
    {
        if (verification.Result == NoSignature
            && verification.LastError is NoSignature
                or SubjectFormUnknown
                or ProviderUnknown)
        {
            return CodeSignatureCheck.NotSigned(path);
        }

        if (!verification.Intact)
        {
            string code = verification.Result.ToString("X8", CultureInfo.InvariantCulture);
            string error = verification.LastError.ToString("X8", CultureInfo.InvariantCulture);
            return CodeSignatureCheck.Invalid(
                path, $"its Authenticode signature is not intact (WinVerifyTrust 0x{code}, last error 0x{error})");
        }

        return verification.LeafCertificate.IsEmpty
            ? CodeSignatureCheck.Invalid(path, "its signing certificate could not be read")
            : CodeSignatureCheck.SignatureCheck(verification.LeafCertificate.Span, pinned);
    }
}
