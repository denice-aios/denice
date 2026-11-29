// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The bundled MV3 speech extension (linux-speech-route): its manifest, content script and service worker ship as content
/// in <see cref="DirectoryName"/> beside the application and are loaded from there with --load-extension; nothing in it is
/// written at run time. Its ID is pinned by the manifest's "key", so the speech endpoint allows exactly <see cref="Origin"/>.
/// <para>
/// How the ID is derived: "key" is the base64 DER SubjectPublicKeyInfo of a fixed 2048-bit RSA public key generated for
/// this development and test extension (its private key was not kept; an unpacked extension needs only the public key).
/// Chromium's extension ID is the first 16 bytes of the SHA-256 of those DER bytes, written as 32 hexadecimal digits with
/// each digit 0-f replaced by the letter a-p. SpeechExtensionTests recomputes it from the shipped manifest.
/// </para>
/// </summary>
internal static class SpeechExtension
{
    /// <summary>The extension's directory name, beside the application.</summary>
    internal const string DirectoryName = "speech-extension";

    /// <summary>The manifest's file name.</summary>
    internal const string ManifestFile = "manifest.json";

    /// <summary>The service worker's file name.</summary>
    internal const string WorkerFile = "worker.js";

    /// <summary>The content script's file name: it runs on the application page and hands the worker the endpoint.</summary>
    internal const string ContentScriptFile = "content.js";

    /// <summary>The extension's ID, pinned by the manifest's "key".</summary>
    internal const string Id = "makgjfheponbbjgfklalblldnihdfoco";

    /// <summary>The Origin the extension's service worker connects from.</summary>
    internal const string Origin = "chrome-extension://" + Id;
}
