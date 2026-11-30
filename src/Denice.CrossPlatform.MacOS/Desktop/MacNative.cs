// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// The diagnostics-build log line (DeniceAudioDiagnostics). Every Objective-C runtime call goes through
/// IObjectiveCRuntime (Denice.CrossPlatform.MacOS.Native); this Foundation import moves with the audio diagnostics probe.
/// </summary>
internal static partial class MacNative
{
    /// <summary>Writes a fixed diagnostic line in builds with DeniceAudioDiagnostics.</summary>
    /// <param name="message">A fixed NSString message without format substitutions.</param>
    [LibraryImport("/System/Library/Frameworks/Foundation.framework/Foundation", EntryPoint = "NSLog")]
    internal static partial void LogProof(nint message);
}
