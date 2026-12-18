// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The Authenticode owner (<c>wintrust.dll</c>): the one owner of <c>WinVerifyTrust</c> and the <c>WTHelper*</c> reads in
/// the native owner table. It verifies a file's Authenticode signature offline (generic verify v2, no UI, no revocation, no
/// network) and reads the primary signer's leaf certificate from the verification state; judging the result against the
/// pinned fingerprints is the caller's.
/// </summary>
public interface IAuthenticode
{
    /// <summary>Verifies the Authenticode signature of <paramref name="path"/> and reads its signer's leaf certificate.</summary>
    /// <param name="path">The file to check.</param>
    /// <returns>What <c>WinVerifyTrust</c> answered, with the leaf certificate when the state held one.</returns>
    AuthenticodeVerification Verify(string path);
}
