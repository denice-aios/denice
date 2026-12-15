// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>The calling thread's COM apartment, as the mixer's output thread and the recording thread hold it.</summary>
public interface IComApartment
{
    /// <summary>
    /// Joins the calling thread to the multithreaded apartment (<c>CoInitializeEx</c>, <c>COINIT_MULTITHREADED</c>). S_OK
    /// and S_FALSE both join; disposing the membership leaves (<c>CoUninitialize</c>) and must happen on the same thread.
    /// </summary>
    /// <param name="membership">The membership, when joined.</param>
    /// <param name="failure">The failure (such as <c>RPC_E_CHANGED_MODE</c>), when not joined.</param>
    /// <returns>Whether the thread joined.</returns>
    bool TryJoinMultithreaded([NotNullWhen(true)] out IDisposable? membership, out ComFailure failure);
}
