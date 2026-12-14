// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>What <see cref="ICodeSigning.Read"/> found.</summary>
public enum SignedCodeOutcome
{
    /// <summary>The path could not be turned into a file URL.</summary>
    NotAFileUrl,

    /// <summary>The path could not be opened as code; <see cref="SignedCode.Status"/> holds the OSStatus.</summary>
    NotCode,

    /// <summary>The code is not signed at all.</summary>
    NotSigned,

    /// <summary>The code signature is not intact; <see cref="SignedCode.Status"/> holds the OSStatus.</summary>
    NotIntact,

    /// <summary>The signing information could not be read; <see cref="SignedCode.Status"/> holds the OSStatus.</summary>
    NoSigningInformation,

    /// <summary>The signature is intact but lists no certificate (an ad-hoc signature).</summary>
    NoCertificate,

    /// <summary>The signature is intact; <see cref="SignedCode.LeafCertificate"/> holds the leaf certificate.</summary>
    Intact,
}
