// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Posix;
using Denice.CrossPlatform.Posix;
using Denice.Desktop;

namespace Denice.CrossPlatform;

/// <summary>
/// Registers Linux's platform services: its file system and system information, the shared desktop core's services, the
/// Linux desktop's own services (<see cref="Linux.Registration.Register"/>) and those of its native and hardware assemblies
/// (Tim's "keep-platformservices":
/// PlatformServices.Register replaces PlatformServices.Create()). <c>Denice.Engine</c>'s Register method is the one
/// caller (DN0029), so the type is <c>internal</c> with an <c>InternalsVisibleTo</c> grant.
/// </summary>
internal static class PlatformServices
{
    /// <summary>
    /// Registers Linux's platform services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IPosixVariant>(_ => new LinuxPosixVariant());
        r.Shared<IPlatformFileSystem>(_ => new PosixFileSystem());
        r.Shared<IPlatformSystem>(_ => new LinuxSystem());
        global::Denice.Desktop.Registration.Register(r);
        Linux.Native.Registration.Register(r);
        Linux.Hardware.Registration.Register(r);
        Linux.Registration.Register(r);
    }
}
