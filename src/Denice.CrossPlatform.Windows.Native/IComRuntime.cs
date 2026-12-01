// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The COM runtime (<c>ole32</c> and <c>combase</c>): the one owner of DENICE's own COM calls in the native owner table —
/// the thread's apartment, DENICE's own <c>CoCreateInstance</c> (never libcef.dll's patched import slot), the COM task
/// allocator that COM callers free out parameters with, the COM wrappers that expose DENICE objects and wrap real ones,
/// IUnknown and vtable calls, the borrowed memory COM calls exchange (out parameters, formats, buffers), and the
/// replacements for libcef.dll's COM and WinRT activation imports. Every pointer stays inside the owner: callers get
/// spans that are valid only while the memory's native owner keeps it, typed reads and writes, and targets the
/// replacements call with no pointers.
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
    /// Copies bytes into memory from the COM task allocator (<c>CoTaskMemAlloc</c>): COM callers free GetId, GetMixFormat
    /// and ISpStreamFormat::GetFormat results with <c>CoTaskMemFree</c>, so those results must come from here.
    /// </summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>The memory, holding a copy of <paramref name="bytes"/>; never zero.</returns>
    /// <exception cref="InvalidOperationException">The allocator returned no memory.</exception>
    nint CopyToTaskMemory(ReadOnlySpan<byte> bytes);

    /// <summary>Frees memory from the COM task allocator (<c>CoTaskMemFree</c>); zero is ignored.</summary>
    /// <param name="memory">The memory.</param>
    void FreeTaskMemory(nint memory);

    /// <summary>Gets the COM interface pointer of a DENICE object, with one reference for the caller.</summary>
    /// <param name="instance">The object.</param>
    /// <param name="iid">The interface.</param>
    /// <returns>The pointer, or zero if the object does not implement it.</returns>
    nint Expose(object instance, in Guid iid);

    /// <summary>Wraps a real COM object for managed calls; the wrapper takes its own reference.</summary>
    /// <typeparam name="T">The generated COM interface.</typeparam>
    /// <param name="pointer">The object.</param>
    /// <returns>The wrapper.</returns>
    T Wrap<T>(nint pointer)
        where T : class;

    /// <summary>Calls IUnknown::QueryInterface.</summary>
    /// <param name="unknown">The object.</param>
    /// <param name="iid">The interface.</param>
    /// <returns>The interface with one reference, or zero.</returns>
    nint QueryInterface(nint unknown, in Guid iid);

    /// <summary>Calls IUnknown::Release; zero is ignored.</summary>
    /// <param name="unknown">The object.</param>
    /// <returns>The remaining count.</returns>
    uint Release(nint unknown);

    /// <summary>Calls a vtable method that takes one pointer and one int and returns an HRESULT.</summary>
    /// <param name="instance">The object.</param>
    /// <param name="slot">The vtable slot.</param>
    /// <param name="pointer">The pointer argument.</param>
    /// <param name="value">The int argument.</param>
    /// <returns>The HRESULT.</returns>
    int CallMethod(nint instance, int slot, nint pointer, int value);

    /// <summary>
    /// Views memory a native caller lends for the duration of one call (a COM out parameter, a format, a buffer).
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="address">The memory; zero only with a zero <paramref name="count"/>.</param>
    /// <param name="count">The elements.</param>
    /// <returns>The view, valid only while the memory's native owner keeps it.</returns>
    Span<T> Borrow<T>(nint address, int count)
        where T : unmanaged;

    /// <summary>Writes one value through an optional out pointer.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="address">The out pointer, or zero.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="false"/> when <paramref name="address"/> is zero and nothing was written.</returns>
    bool Store<T>(nint address, T value)
        where T : unmanaged;

    /// <summary>Reads a zero-terminated UTF-16 string, as COM passes endpoint ids.</summary>
    /// <param name="text">The string, or zero.</param>
    /// <returns>The string; empty for zero.</returns>
    string ReadString(nint text);

    /// <summary>
    /// Builds the replacements for libcef.dll's <c>CoCreateInstance</c> and <c>CoGetClassObject</c> imports, which hand
    /// each call to <paramref name="target"/>. The <c>CoGetClassObject</c> replacement then calls DENICE's own
    /// <c>CoGetClassObject</c>. One target per process: a later call replaces the target.
    /// </summary>
    /// <param name="target">The target.</param>
    /// <returns>The replacement function addresses.</returns>
    ComActivationHooks HookActivation(IComActivationTarget target);

    /// <summary>
    /// Proof diagnostics: builds the replacements for libcef.dll's <c>RoActivateInstance</c> and
    /// <c>RoGetActivationFactory</c> imports, and for <paramref name="activateAudioInterface"/> (MMDevAPI's
    /// <c>ActivateAudioInterfaceAsync</c>); each reports the call to <paramref name="probe"/> and then calls the real
    /// function unchanged.
    /// </summary>
    /// <param name="probe">The probe.</param>
    /// <param name="activateAudioInterface">The real <c>ActivateAudioInterfaceAsync</c>, or zero when it is not hooked.</param>
    /// <returns>The replacement function addresses.</returns>
    WinRtActivationHooks HookWinRtActivation(IComActivationProbe probe, nint activateAudioInterface);
}
