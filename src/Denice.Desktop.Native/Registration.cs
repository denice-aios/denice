// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Native;

/// <summary>
/// Registers the shared desktop core's native owner: the CEF library's. Denice.Desktop's <c>Registration.Register</c> calls
/// it; code gets the owner with <c>ServiceLookup.Get</c> where it uses it.
/// </summary>
public static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<ICefRuntimeLoader>(_ => new CefRuntimeLoader());
    }
}
