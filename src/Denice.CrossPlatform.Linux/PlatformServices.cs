// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Posix;
using Denice.CrossPlatform.Posix;
using Denice.Desktop;

namespace Denice.CrossPlatform;

/// <summary>
/// Registers Linux's platform services: its file system and system information (with the kernel's system files it reads), the shared desktop core's services, the
/// Linux desktop's own services (<see cref="Linux.Registration.Register"/>) and those of its native assembly (the native owners and
/// the hardware owners)
/// (Tim's "keep-platformservices":
/// PlatformServices.Register replaces PlatformServices.Create()). <c>Denice.Engine</c>'s Register method is the one
/// caller (DN0029), so the type is <c>internal</c> with an <c>InternalsVisibleTo</c> grant.
/// </summary>
public static class PlatformServices
{
    /// <summary>
    /// Registers Linux's platform services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IPosixVariant>(_ => new LinuxPosixVariant());
        Posix.Registration.Register(r);
        r.Shared<ISystemFiles>(_ => new SystemFiles());
        r.Shared<IPlatformSystem>(_ => new LinuxSystem());
        global::Denice.Desktop.Registration.Register(r);
        Linux.Native.Registration.Register(r);
        Linux.Registration.Register(r);
    }
}
