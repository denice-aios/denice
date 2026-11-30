// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows;

/// <summary>
/// The Windows <see cref="IPlatformSystem"/>: the one owner of the system-information calls, reading the machine model as
/// the SMBIOS system product name from the raw SMBIOS firmware table (<c>GetSystemFirmwareTable('RSMB')</c>). It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class WindowsSystem : IPlatformSystem
{
    // 'RSMB', the raw SMBIOS firmware table provider.
    private const uint RawSmbiosProvider = 0x52534D42;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private WindowsSystem()
    {
    }

    /// <inheritdoc />
    public string? GetMachineModel()
    {
        uint size = WindowsNativeMethods.GetSystemFirmwareTable(RawSmbiosProvider, 0, null, 0);
        if (size == 0)
        {
            return null;
        }

        byte[] table = new byte[size];
        uint written = WindowsNativeMethods.GetSystemFirmwareTable(RawSmbiosProvider, 0, table, size);
        return written == 0 || written > size ? null : SmbiosTable.ReadSystemProductName(table.AsSpan(0, (int)written));
    }

    /// <summary>Creates the Windows system information.</summary>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create() => new WindowsSystem();
}
