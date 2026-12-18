// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="ICodeSigning"/> adapter: the single owner of the <c>Security</c> framework in the native owner
/// table. Its <c>LibraryImport</c> declarations are its own private members; Core Foundation's URL, dictionary, array and
/// data calls go through <see cref="ICoreFoundation"/>. Every Security object a <c>Create</c>/<c>Copy</c> function
/// returns is owned as a <see cref="RetainedObject"/> and released with <c>CFRelease</c>. It is <c>internal</c>, made
/// only in its assembly's <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed partial class CodeSigning : ICodeSigning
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

    // A system framework is never unloaded while the process runs: it is loaded once and its handle kept for the process
    // here, in its owner.
    private static IntPtr securityLibrary;

    // The exported CFStringRef key of the signing-information dictionary entry that holds the certificate chain, leaf
    // first. Read from the Security framework's export table, never re-spelled as its string value.
    private const string CertificatesKeySymbol = "kSecCodeInfoCertificates";

    /// <summary>
    /// Initializes a new instance of the <see cref="CodeSigning"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal CodeSigning()
    {
    }

    /// <inheritdoc />
    public SignedCode Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        ICoreFoundation coreFoundation = ServiceLookup.Get<ICoreFoundation>();
        using RetainedObject url = coreFoundation.CreateFileUrl(path);
        if (url.IsInvalid)
        {
            return Outcome(SignedCodeOutcome.NotAFileUrl);
        }

        int status = SecStaticCodeCreateWithPath(url, DefaultFlags, out IntPtr created);
        using RetainedObject staticCode = coreFoundation.Own(created);
        return status != Success ? Outcome(SignedCodeOutcome.NotCode, status) : ReadStaticCode(staticCode);
    }

    private static SignedCode ReadStaticCode(RetainedObject staticCode)
    {
        int validity = SecStaticCodeCheckValidity(staticCode, StrictValidityFlags, IntPtr.Zero);
        if (validity == CodeNotSigned)
        {
            return Outcome(SignedCodeOutcome.NotSigned);
        }

        if (validity != Success)
        {
            return Outcome(SignedCodeOutcome.NotIntact, validity);
        }

        int copied = SecCodeCopySigningInformation(staticCode, SigningInformationFlags, out IntPtr copiedInformation);
        using RetainedObject information = ServiceLookup.Get<ICoreFoundation>().Own(copiedInformation);
        if (copied != Success)
        {
            return Outcome(SignedCodeOutcome.NoSigningInformation, copied);
        }

        byte[]? leaf = LeafCertificate(information);
        return leaf is null ? Outcome(SignedCodeOutcome.NoCertificate) : new SignedCode(SignedCodeOutcome.Intact, Success, leaf);
    }

    private static SignedCode Outcome(SignedCodeOutcome outcome, int status = Success) => new(outcome, status, ReadOnlyMemory<byte>.Empty);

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
        if (securityLibrary == 0)
        {
            securityLibrary = NativeLibrary.Load(Security);
        }

        return Marshal.ReadIntPtr(NativeLibrary.GetExport(securityLibrary, CertificatesKeySymbol));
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
