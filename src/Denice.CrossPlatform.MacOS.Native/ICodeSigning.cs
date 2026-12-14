// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The Apple code signature of an app bundle or Mach-O executable, read with the Security framework: the one owner of the
/// <c>Security</c> framework in the native owner table. It proves the signature intact and reads the leaf signing
/// certificate; judging that certificate against the pinned fingerprints is the caller's.
/// </summary>
public interface ICodeSigning
{
    /// <summary>
    /// Checks the signature with <c>SecStaticCodeCheckValidity</c> (strict, all architectures, nested code, no
    /// requirement: the check <c>codesign --verify --strict</c> makes, which does not need the signer to chain to a trusted
    /// root) and, when it is intact, reads the leaf certificate with <c>SecCodeCopySigningInformation</c>.
    /// </summary>
    /// <param name="path">The bundle or executable path.</param>
    /// <returns>What the check found.</returns>
    SignedCode Read(string path);
}
