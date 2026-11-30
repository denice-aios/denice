// Copyright (c) Denice.ai. All rights reserved.

using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// Media Foundation's process runtime reference. The per-OS assembly's session balances it with the calling thread's COM
/// apartment reference and keeps both on that thread.
/// </summary>
internal static class MediaFoundationRuntime
{
    /// <summary>Acquires a Media Foundation runtime reference (<c>MFStartup</c>).</summary>
    internal static void Start() => MediaFactory.MFStartup().CheckError();

    /// <summary>Releases a Media Foundation runtime reference (<c>MFShutdown</c>).</summary>
    internal static void Stop() => MediaFactory.MFShutdown().CheckError();
}
