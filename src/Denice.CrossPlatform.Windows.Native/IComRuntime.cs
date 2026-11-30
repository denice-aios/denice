// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The COM runtime (<c>ole32</c>): the one owner of DENICE's own ole32 calls in the native owner table — the thread's
/// apartment, DENICE's own <c>CoCreateInstance</c> (never libcef.dll's patched import slot) and the COM task allocator
/// that COM callers free out parameters with.
/// </summary>
internal interface IComRuntime
{
    /// <summary>Joins the calling thread to the multithreaded COM apartment (<c>CoInitializeEx</c>, <c>COINIT_MULTITHREADED</c>).</summary>
    /// <returns>The HRESULT: S_OK and S_FALSE each take one reference that <see cref="Uninitialize"/> releases.</returns>
    int InitializeMultithreaded();

    /// <summary>Releases one successful COM initialization on the calling thread (<c>CoUninitialize</c>).</summary>
    void Uninitialize();

    /// <summary>Creates a COM object (<c>CoCreateInstance</c>).</summary>
    /// <param name="clsid">The class.</param>
    /// <param name="outer">The aggregating object, or zero.</param>
    /// <param name="context">The CLSCTX.</param>
    /// <param name="iid">The interface.</param>
    /// <param name="instance">Receives the interface with one reference, or zero.</param>
    /// <returns>The HRESULT.</returns>
    int CreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    /// <summary>
    /// Allocates memory from the COM task allocator (<c>CoTaskMemAlloc</c>): COM callers free GetId, GetMixFormat and
    /// ISpStreamFormat::GetFormat results with <c>CoTaskMemFree</c>, so those results must come from here.
    /// </summary>
    /// <param name="bytes">The size.</param>
    /// <returns>The memory; never zero.</returns>
    /// <exception cref="InvalidOperationException">The allocator returned no memory.</exception>
    nint AllocateTaskMemory(nuint bytes);
}
