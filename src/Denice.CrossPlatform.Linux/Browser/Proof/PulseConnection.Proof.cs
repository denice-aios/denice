// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>Proof only (DeniceAudioRedirectionProof): the speech sink's module operations. Normal builds do not compile it.</summary>
internal sealed unsafe partial class PulseConnection
{
    /// <summary>Gets the success callback (context, success, mainloop) that signals the mainloop given as its userdata.</summary>
    internal static nint SuccessCallback => (nint)(delegate* unmanaged<nint, int, nint, void>)&Succeeded;

    /// <summary>Connects to the default server; throws when none answers.</summary>
    /// <param name="name">The client name.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The connection.</returns>
    internal static PulseConnection Open(string name, TimeProvider clock) =>
        TryOpen(name, clock) ?? throw new InvalidOperationException("DENICE could not connect to the PulseAudio-compatible server.");

    /// <summary>Waits for an operation to finish, then releases it.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="clock">The injected clock.</param>
    /// <param name="what">What the operation does, for the failure.</param>
    internal void Await(nint operation, TimeProvider clock, string what)
    {
        if (operation == 0)
        {
            throw new InvalidOperationException($"PulseAudio refused to {what}.");
        }

        WaitUntil(() => PulseNative.OperationGetState(operation) != PulseNative.OperationRunning, clock, what);
        Locked(() => PulseNative.OperationUnref(operation));
    }

    [UnmanagedCallersOnly]
    private static void Succeeded(nint source, int success, nint mainloop) => PulseNative.MainloopSignal(mainloop, 0);
}
