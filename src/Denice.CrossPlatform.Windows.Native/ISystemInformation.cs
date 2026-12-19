// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The system-information owner (<c>kernel32.dll</c>'s <c>GetSystemFirmwareTable</c>, <c>IsWow64Process2</c> and
/// <c>GetLogicalProcessorInformationEx</c>, and <c>advapi32.dll</c>'s <c>RegGetValueW</c>): the one owner of those calls in
/// the native owner table. The Windows system information reads the firmware table, the registry, the machine's own
/// architecture and the processor records through it, and makes the facts from them itself.
/// </summary>
public interface ISystemInformation
{
    /// <summary>Copies a whole firmware table (<c>GetSystemFirmwareTable</c>): the first call measures, the second reads.</summary>
    /// <param name="provider">The provider, such as <c>'RSMB'</c> for the raw SMBIOS table.</param>
    /// <returns>The table, or <see langword="null"/> when the firmware gave none.</returns>
    byte[]? ReadFirmwareTable(uint provider);

    /// <summary>
    /// Reads a value under <c>HKEY_LOCAL_MACHINE</c> (<c>RegGetValueW</c>). With a <see langword="null"/> buffer it stores
    /// the value's size in <paramref name="length"/>; otherwise it copies the value and stores the bytes written.
    /// </summary>
    /// <param name="key">The subkey's path.</param>
    /// <param name="name">The value's name.</param>
    /// <param name="types">The value types accepted (<c>RRF_RT_*</c>).</param>
    /// <param name="data">The buffer, or <see langword="null"/> to measure.</param>
    /// <param name="length">The buffer's byte length on entry; the value's on return.</param>
    /// <returns>Zero on success, or a Win32 error code.</returns>
    int ReadLocalMachineValue(string key, string name, uint types, byte[]? data, ref uint length);

    /// <summary>Reads the machine's own type (<c>IsWow64Process2</c>), whatever the process runs as.</summary>
    /// <param name="nativeMachine">The native machine type (<c>IMAGE_FILE_MACHINE_*</c>).</param>
    /// <param name="win32Error">The Win32 error when the read failed; zero otherwise.</param>
    /// <returns><see langword="true"/> when it was read.</returns>
    /// <exception cref="System.EntryPointNotFoundException">This Windows has no <c>IsWow64Process2</c>.</exception>
    bool TryReadNativeMachine(out ushort nativeMachine, out int win32Error);

    /// <summary>
    /// Copies the processor relationship records (<c>GetLogicalProcessorInformationEx</c>): the first call measures, the
    /// second reads.
    /// </summary>
    /// <param name="relationship">The relationship, such as <c>RelationProcessorCore</c>.</param>
    /// <param name="win32Error">The Win32 error when the read failed; zero otherwise.</param>
    /// <returns>The records, or <see langword="null"/> when they could not be read.</returns>
    byte[]? ReadProcessorRecords(int relationship, out int win32Error);
}
