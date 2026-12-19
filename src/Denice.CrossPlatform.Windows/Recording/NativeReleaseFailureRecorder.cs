// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// The Windows owner of <see cref="INativeReleaseFailures"/>: records what goes wrong while the native release keeper waits
/// for native code to let go of a callback into its first-wins <see cref="Failures"/>, at the <see cref="NativeRelease"/>
/// site. A callback still held at shutdown is recorded as an <see cref="InvalidOperationException"/> naming it.
/// </summary>
internal sealed class NativeReleaseFailureRecorder : INativeReleaseFailures
{
    /// <summary>
    /// The native release keeper's checks: a COM failure from the reference count or the callback's disposal, a callback
    /// already disposed, and a callback still held at shutdown are its documented failures.
    /// </summary>
    internal static readonly CallbackSite NativeRelease = CallbackSite.Create(
        nameof(NativeRelease), typeof(COMException), typeof(ObjectDisposedException), typeof(InvalidOperationException));

    /// <summary>
    /// Initializes a new instance of the <see cref="NativeReleaseFailureRecorder"/> class. Made only in the platform's
    /// Register method.
    /// </summary>
    internal NativeReleaseFailureRecorder()
    {
    }

    /// <summary>Gets the recorded failures.</summary>
    internal CallbackFailures Failures { get; } = new();

    /// <inheritdoc />
    public bool CheckFailed(string callback, Exception failure) => Failures.Record(NativeRelease, failure);

    /// <inheritdoc />
    public void StillHeldAtShutdown(string callback) =>
        _ = Failures.Record(NativeRelease, new InvalidOperationException($"Native code still held the {callback} callback when the native release keeper shut down."));
}
