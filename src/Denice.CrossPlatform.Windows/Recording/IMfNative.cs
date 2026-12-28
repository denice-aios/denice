// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// Balances COM initialization on the recording owner thread (<see cref="MfNative"/>); the registered
/// <see cref="MediaSessionMaker"/> opens its session here.
/// </summary>
internal interface IMfNative
{
    /// <summary>Begins a balanced COM and Media Foundation lifetime on the calling thread.</summary>
    /// <returns>The thread-affine lifetime owner.</returns>
    /// <exception cref="InvalidOperationException">The thread could not join the multithreaded apartment (such as
    /// <c>RPC_E_CHANGED_MODE</c>); the message names the HRESULT.</exception>
    MfNative.Session OpenSession();
}
