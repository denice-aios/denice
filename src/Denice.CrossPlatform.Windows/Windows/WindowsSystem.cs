// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows;

/// <summary>
/// The Windows <see cref="IPlatformSystem"/>: the one owner of the system-information calls, reading the machine model as
/// the SMBIOS system product name from the raw SMBIOS firmware table (<c>GetSystemFirmwareTable('RSMB')</c>). It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class WindowsSystem : IPlatformSystem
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
        uint size = GetSystemFirmwareTable(RawSmbiosProvider, 0, null, 0);
        if (size == 0)
        {
            return null;
        }

        byte[] table = new byte[size];
        uint written = GetSystemFirmwareTable(RawSmbiosProvider, 0, table, size);
        return written == 0 || written > size ? null : SmbiosTable.ReadSystemProductName(table.AsSpan(0, (int)written));
    }

    /// <summary>Creates the Windows system information.</summary>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create() => new WindowsSystem();

    /// <summary>
    /// Copies a firmware table (<c>GetSystemFirmwareTable</c>); used for the raw SMBIOS table (<c>'RSMB'</c>) that holds
    /// the system product name. With a <see langword="null"/> buffer it returns the size the table needs.
    /// </summary>
    /// <param name="firmwareTableProviderSignature">The provider, for example <c>'RSMB'</c>.</param>
    /// <param name="firmwareTableId">The table identifier; zero for the raw SMBIOS table.</param>
    /// <param name="firmwareTableBuffer">The buffer, or <see langword="null"/> to measure.</param>
    /// <param name="bufferSize">The buffer's byte length.</param>
    /// <returns>The bytes written, the bytes needed when the buffer is too small, or zero on failure.</returns>
    [LibraryImport("kernel32.dll", EntryPoint = "GetSystemFirmwareTable", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableId, [Out] byte[]? firmwareTableBuffer, uint bufferSize);
}
