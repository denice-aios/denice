// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Posix;

/// <summary>
/// The code-signature half of the macOS POSIX variant: the Apple code signature of an app bundle or Mach-O executable,
/// checked with the Security framework. It lives on the macOS <c>IPosixVariant</c>, the macOS half of the file system's
/// native owner, which owns the Security framework in the native owner table (DN0101); Core Foundation's URL, dictionary,
/// array and data calls go through <see cref="ICoreFoundation"/>.
/// <c>SecStaticCodeCheckValidity</c> (strict, all architectures, nested code, no requirement) proves the signature
/// intact — the same check <c>codesign --verify --strict</c> makes, which does not need the signer to chain to a
/// trusted root, so Denice's self-signed certificate passes it. The leaf signing certificate is then read with
/// <c>SecCodeCopySigningInformation</c> and judged against the pinned fingerprints by the shared
/// <see cref="CodeSignatureVerdict"/>. Compiled only into the macOS project; the Linux variant reports that Linux has no
/// OS code signature. Every Security object a <c>Create</c>/<c>Copy</c> function returns is owned as a
/// <see cref="RetainedObject"/> and released with <c>CFRelease</c>.
/// </summary>
internal sealed partial class MacPosixVariant
{
    /// <summary>The Security framework binary.</summary>
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";

    /// <summary>kSecCSDefaultFlags.</summary>
    private const uint DefaultFlags = 0;

    /// <summary>
    /// kSecCSCheckAllArchitectures | kSecCSCheckNestedCode | kSecCSStrictValidate: validate every architecture of a
    /// universal binary, every nested piece of code in a bundle, and apply the strict validation <c>codesign --verify
    /// --strict</c> applies.
    /// </summary>
    private const uint StrictValidityFlags = (1u << 0) | (1u << 3) | (1u << 4);

    /// <summary>kSecCSSigningInformation: include the signing certificates in the signing information.</summary>
    private const uint SigningInformationFlags = 1u << 1;

    /// <summary>errSecSuccess.</summary>
    private const int Success = 0;

    /// <summary>errSecCSUnsigned: the code object is not signed at all.</summary>
    private const int CodeNotSigned = -67062;

    // The exported CFStringRef key of the signing-information dictionary entry that holds the certificate chain, leaf
    // first. Read from the Security framework's export table, never re-spelled as its string value.
    private const string CertificatesKeySymbol = "kSecCodeInfoCertificates";

    /// <inheritdoc />
    public CodeSignatureFormat CodeSignatureFormat => CodeSignatureFormat.AppleCodeSignature;

    /// <inheritdoc />
    public CodeSignatureCheck CheckCodeSignature(string path, IReadOnlyCollection<string> pinnedSignerSha256)
    {
        ICoreFoundation coreFoundation = ServiceLookup.Get<ICoreFoundation>();
        using RetainedObject url = coreFoundation.CreateFileUrl(path);
        if (url.IsInvalid)
        {
            return CodeSignatureVerdict.Invalid(path, "the path could not be turned into a file URL");
        }

        int status = SecStaticCodeCreateWithPath(url, DefaultFlags, out IntPtr created);
        using RetainedObject staticCode = coreFoundation.Own(created);
        if (status != Success)
        {
            return CodeSignatureVerdict.Invalid(path, $"it could not be opened as code (OSStatus {status})");
        }

        return CheckStaticCode(path, staticCode, pinnedSignerSha256);
    }

    private static CodeSignatureCheck CheckStaticCode(string path, RetainedObject staticCode, IReadOnlyCollection<string> pinned)
    {
        ICoreFoundation coreFoundation = ServiceLookup.Get<ICoreFoundation>();
        int validity = SecStaticCodeCheckValidity(staticCode, StrictValidityFlags, IntPtr.Zero);
        if (validity == CodeNotSigned)
        {
            return CodeSignatureVerdict.NotSigned(path);
        }

        if (validity != Success)
        {
            return CodeSignatureVerdict.Invalid(path, $"its code signature is not intact (OSStatus {validity})");
        }

        int copied = SecCodeCopySigningInformation(staticCode, SigningInformationFlags, out IntPtr copiedInformation);
        using RetainedObject information = coreFoundation.Own(copiedInformation);
        if (copied != Success)
        {
            return CodeSignatureVerdict.Invalid(path, $"its signing information could not be read (OSStatus {copied})");
        }

        byte[]? leaf = LeafCertificate(information);
        return leaf is null
            ? CodeSignatureVerdict.NoSigningCertificate(path)
            : CodeSignatureVerdict.Signed(leaf, pinned);
    }

    // The DER bytes of the first (leaf) certificate in the signing information, or null when it lists none (an ad-hoc
    // signature carries no certificate).
    private static byte[]? LeafCertificate(RetainedObject information)
    {
        ICoreFoundation coreFoundation = ServiceLookup.Get<ICoreFoundation>();
        IntPtr certificates = coreFoundation.DictionaryValue(information, CertificatesKey());
        if (certificates == IntPtr.Zero || coreFoundation.ArrayCount(certificates) == 0)
        {
            return null;
        }

        using RetainedObject data = coreFoundation.Own(SecCertificateCopyData(coreFoundation.ArrayValue(certificates, 0)));
        return coreFoundation.CopyBytes(data);
    }

    // The kSecCodeInfoCertificates CFStringRef, read through the exported symbol (a pointer to the CFStringRef). The
    // Security framework is part of the OS and already loaded by the calls above, so loading it again only takes a
    // reference; it is never unloaded.
    private static IntPtr CertificatesKey()
    {
        IntPtr security = NativeLibrary.Load(Security);
        return Marshal.ReadIntPtr(NativeLibrary.GetExport(security, CertificatesKeySymbol));
    }

    // Creates a static code object for a file or bundle on disk (SecStaticCodeCreateWithPath); the caller owns it.
    [LibraryImport(Security, EntryPoint = "SecStaticCodeCreateWithPath")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecStaticCodeCreateWithPath(RetainedObject path, uint flags, out IntPtr staticCode);

    // Validates a static code object's signature against the file contents (SecStaticCodeCheckValidity). With no
    // requirement it proves the signature intact; it does not require the signer to chain to a trusted root.
    [LibraryImport(Security, EntryPoint = "SecStaticCodeCheckValidity")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecStaticCodeCheckValidity(RetainedObject staticCode, uint flags, IntPtr requirement);

    // Reads a code object's signing information (SecCodeCopySigningInformation); the caller owns the dictionary.
    [LibraryImport(Security, EntryPoint = "SecCodeCopySigningInformation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SecCodeCopySigningInformation(RetainedObject code, uint flags, out IntPtr information);

    // Copies a certificate's DER encoding (SecCertificateCopyData); the caller owns the data.
    [LibraryImport(Security, EntryPoint = "SecCertificateCopyData")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial IntPtr SecCertificateCopyData(IntPtr certificate);
}
