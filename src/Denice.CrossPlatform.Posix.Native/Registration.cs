// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Posix.Native;

/// <summary>
/// Registers the POSIX native owner this assembly holds: the libc file calls. The shared POSIX assembly's
/// <c>Registration.Register</c> calls it; code gets the owner with <c>ServiceLookup.Get</c> where it uses it.
/// </summary>
public static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<ILibcFiles>(_ => new LibcFiles());
    }
}
