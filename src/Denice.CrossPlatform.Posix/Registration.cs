// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Posix;

/// <summary>
/// Registers the POSIX services this assembly holds, the shared POSIX file system, with its native assembly's owner (the
/// libc file calls). The per-OS
/// <c>PlatformServices.Register</c> of each POSIX platform calls it, after registering its own <see cref="IPosixVariant"/>.
/// </summary>
public static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        Native.Registration.Register(r);
        r.Shared<IPlatformFileSystem>(_ => new PosixFileSystem());
    }
}
