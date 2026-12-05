// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Posix;

/// <summary>
/// Registers the POSIX services this assembly holds: the shared POSIX file system. The per-OS
/// <c>PlatformServices.Register</c> of each POSIX platform calls it, after registering its own <see cref="IPosixVariant"/>.
/// </summary>
internal static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IPlatformFileSystem>(_ => new PosixFileSystem());
    }
}
