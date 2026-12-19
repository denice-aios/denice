// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>What one <c>WinVerifyTrust</c> check of a file found (<see cref="IAuthenticode.Verify"/>).</summary>
/// <param name="Result">The <c>WinVerifyTrust</c> result: zero when trusted, otherwise an HRESULT such as
/// <c>TRUST_E_NOSIGNATURE</c> or <c>CERT_E_UNTRUSTEDROOT</c>.</param>
/// <param name="LastError">The last Win32 error the verify left, which tells why a <c>TRUST_E_NOSIGNATURE</c> came.</param>
/// <param name="Intact">Whether the file digest and the signature verified: a zero result, or <c>CERT_E_UNTRUSTEDROOT</c>
/// or <c>CERT_E_CHAINING</c>, which <c>WinVerifyTrust</c> reports only after both verified.</param>
/// <param name="LeafCertificate">The DER bytes of the primary signer's leaf certificate when the signature is intact and
/// the verification state holds one; otherwise empty (a certificate is never empty).</param>
public sealed record AuthenticodeVerification(int Result, int LastError, bool Intact, ReadOnlyMemory<byte> LeafCertificate);
