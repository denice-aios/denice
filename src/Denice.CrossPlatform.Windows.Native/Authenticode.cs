// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The <see cref="IAuthenticode"/> owner: <c>WinVerifyTrust</c> with the generic-verify-v2 action (no UI, no revocation, no
/// network), then, when the signature is intact, the three <c>WTHelper*</c> reads of the signer's leaf certificate out of
/// the verification state, which is closed after. Every binding is blittable (handles and structure pointers are
/// <see cref="IntPtr"/>, Win32 <c>BOOL</c> is <see cref="int"/>, and the two structures are blittable) and binds with a
/// System32-only search path. Made only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed partial class Authenticode : IAuthenticode
{
    // WTD_UI_NONE: never show UI. WTD_REVOKE_NONE: no revocation checks. WTD_CHOICE_FILE: the subject is a file.
    private const uint UiNone = 2;
    private const uint RevokeNone = 0;
    private const uint ChoiceFile = 1;

    // WTD_STATEACTION_VERIFY: verify and keep the state for reading the signer; WTD_STATEACTION_CLOSE: free it.
    private const uint StateActionVerify = 1;
    private const uint StateActionClose = 2;

    // WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL: no revocation checks and no network retrieval.
    private const uint OfflineProviderFlags = 0x00000010 | 0x00001000;

    // CERT_E_UNTRUSTEDROOT and CERT_E_CHAINING: the digest and signature are valid but no chain to a trusted root, the
    // expected results for Denice's self-signed certificate.
    private const int UntrustedRoot = unchecked((int)0x800B0109);
    private const int Chaining = unchecked((int)0x800B010A);

    // INVALID_HANDLE_VALUE as the WinVerifyTrust window: there is no interactive user.
    private static readonly IntPtr NoInteractiveUser = new(-1);

    // The WINTRUST_ACTION_GENERIC_VERIFY_V2 action ({00AAC56B-CD44-11d0-8CC2-00C04FC295EE}).
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Initializes a new instance of the <see cref="Authenticode"/> class.</summary>
    internal Authenticode()
    {
    }

    /// <inheritdoc />
    public AuthenticodeVerification Verify(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        int fileInfoSize = Marshal.SizeOf<WintrustFileInfo>();
        IntPtr filePath = Marshal.StringToHGlobalUni(path);
        IntPtr file = Marshal.AllocHGlobal(fileInfoSize);
        try
        {
            Marshal.StructureToPtr(
                new WintrustFileInfo { StructSize = (uint)fileInfoSize, FilePath = filePath }, file, fDeleteOld: false);
            var data = new WintrustData
            {
                StructSize = (uint)Marshal.SizeOf<WintrustData>(),
                UiChoice = UiNone,
                RevocationChecks = RevokeNone,
                UnionChoice = ChoiceFile,
                File = file,
                StateAction = StateActionVerify,
                ProviderFlags = OfflineProviderFlags,
            };
            Guid action = GenericVerifyV2;
            int result = WinVerifyTrust(NoInteractiveUser, ref action, ref data);
            int lastError = Marshal.GetLastPInvokeError();
            try
            {
                bool intact = result is 0 or UntrustedRoot or Chaining;
                return new AuthenticodeVerification(result, lastError, intact, intact ? LeafCertificate(data.StateData) : ReadOnlyMemory<byte>.Empty);
            }
            finally
            {
                data.StateAction = StateActionClose;
                _ = WinVerifyTrust(NoInteractiveUser, ref action, ref data);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(file);
            Marshal.FreeHGlobal(filePath);
        }
    }

    // The DER bytes of the primary signer's leaf certificate in the verification state, or empty when the state holds
    // none. CRYPT_PROVIDER_CERT starts { DWORD cbStruct; PCCERT_CONTEXT pCert; … } and CERT_CONTEXT is
    // { DWORD dwCertEncodingType; BYTE* pbCertEncoded; DWORD cbCertEncoded; … }; each pointer-sized field is aligned to
    // the pointer size, so pCert and pbCertEncoded sit at offset IntPtr.Size and cbCertEncoded at 2 * IntPtr.Size.
    private static ReadOnlyMemory<byte> LeafCertificate(IntPtr state)
    {
        IntPtr providerData = WTHelperProvDataFromStateData(state);
        IntPtr signer = providerData == IntPtr.Zero
            ? IntPtr.Zero
            : WTHelperGetProvSignerFromChain(providerData, 0, 0, 0);
        IntPtr providerCertificate = signer == IntPtr.Zero
            ? IntPtr.Zero
            : WTHelperGetProvCertFromChain(signer, 0);
        IntPtr context = providerCertificate == IntPtr.Zero
            ? IntPtr.Zero
            : Marshal.ReadIntPtr(providerCertificate, IntPtr.Size);
        if (context == IntPtr.Zero)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        byte[] der = new byte[Marshal.ReadInt32(context, 2 * IntPtr.Size)];
        Marshal.Copy(Marshal.ReadIntPtr(context, IntPtr.Size), der, 0, der.Length);
        return der;
    }

    // WinVerifyTrust: zero when trusted; otherwise an HRESULT, with the last error telling why a TRUST_E_NOSIGNATURE came.
    [LibraryImport("wintrust.dll", EntryPoint = "WinVerifyTrust", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int WinVerifyTrust(IntPtr window, ref Guid action, ref WintrustData data);

    // WTHelperProvDataFromStateData: the CRYPT_PROVIDER_DATA of a verification state, or zero.
    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperProvDataFromStateData")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr WTHelperProvDataFromStateData(IntPtr stateData);

    // WTHelperGetProvSignerFromChain: a signer (index 0, the primary) from the provider data, or zero.
    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperGetProvSignerFromChain")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr WTHelperGetProvSignerFromChain(
        IntPtr providerData,
        uint signerIndex,
        int counterSigner,
        uint counterSignerIndex);

    // WTHelperGetProvCertFromChain: a certificate (index 0, the leaf) from a signer's chain, or zero.
    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperGetProvCertFromChain")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint certificateIndex);
}
