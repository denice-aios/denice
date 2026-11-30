// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// What the replacements for libcef.dll's COM activation imports hand each call to (<see cref="IComRuntime.HookActivation"/>).
/// The per-OS redirection implements it with no pointers. It must not let an exception escape, because Chromium calls it
/// across the native ABI.
/// </summary>
internal interface IComActivationTarget
{
    /// <summary>libcef.dll's <c>CoCreateInstance</c>.</summary>
    /// <param name="clsid">The class.</param>
    /// <param name="outer">The aggregating object, or zero.</param>
    /// <param name="context">The CLSCTX.</param>
    /// <param name="iid">The interface.</param>
    /// <param name="instance">Receives the object with one reference, or zero.</param>
    /// <returns>The HRESULT.</returns>
    int CreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    /// <summary>Sees libcef.dll's <c>CoGetClassObject</c> before the real one runs.</summary>
    /// <param name="clsid">The class asked for.</param>
    void OnClassObject(in Guid clsid);
}
