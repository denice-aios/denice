// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The <see cref="ISystemInformation"/> owner: the raw firmware table (<c>GetSystemFirmwareTable</c>), the registry under
/// <c>HKEY_LOCAL_MACHINE</c> (<c>RegGetValueW</c>), the machine's own type (<c>IsWow64Process2</c>) and the processor
/// relationship records (<c>GetLogicalProcessorInformationEx</c>). Made only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed partial class SystemInformation : ISystemInformation
{
    // HKEY_LOCAL_MACHINE, ((HKEY)(ULONG_PTR)((LONG)0x80000002)): sign-extended on 64-bit Windows.
    private static readonly nint LocalMachine = unchecked((int)0x80000002);

    // The current process's pseudo handle, (HANDLE)-1, which GetCurrentProcess returns.
    private static readonly nint CurrentProcess = -1;

    /// <summary>Initializes a new instance of the <see cref="SystemInformation"/> class.</summary>
    internal SystemInformation()
    {
    }

    /// <inheritdoc />
    public byte[]? ReadFirmwareTable(uint provider)
    {
        uint size = GetSystemFirmwareTable(provider, 0, null, 0);
        if (size == 0)
        {
            return null;
        }

        byte[] table = new byte[size];
        uint written = GetSystemFirmwareTable(provider, 0, table, size);
        return written == 0 || written > size ? null : table.AsSpan(0, (int)written).ToArray();
    }

    /// <inheritdoc />
    public int ReadLocalMachineValue(string key, string name, uint types, byte[]? data, ref uint length) =>
        RegGetValue(LocalMachine, key, name, types, out _, data, ref length);

    /// <inheritdoc />
    public bool TryReadNativeMachine(out ushort nativeMachine, out int win32Error)
    {
        bool read = IsWow64Process2(CurrentProcess, out _, out nativeMachine);
        win32Error = read ? 0 : Marshal.GetLastPInvokeError();
        return read;
    }

    /// <inheritdoc />
    public byte[]? ReadProcessorRecords(int relationship, out int win32Error)
    {
        uint length = 0;
        _ = GetLogicalProcessorInformationEx(relationship, null, ref length);
        byte[] records = new byte[length];
        if (length == 0 || !GetLogicalProcessorInformationEx(relationship, records, ref length))
        {
            win32Error = Marshal.GetLastPInvokeError();
            return null;
        }

        win32Error = 0;
        return records.AsSpan(0, (int)length).ToArray();
    }

    // GetSystemFirmwareTable: the bytes written, the bytes needed when the buffer is too small, or zero on failure.
    [LibraryImport("kernel32.dll", EntryPoint = "GetSystemFirmwareTable", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableId, [Out] byte[]? firmwareTableBuffer, uint bufferSize);

    // RegGetValueW: zero on success, or a Win32 error code; with a null buffer it stores the value's size.
    [LibraryImport("advapi32.dll", EntryPoint = "RegGetValueW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int RegGetValue(nint key, string subKey, string valueName, uint flags, out uint type, [Out] byte[]? data, ref uint dataLength);

    // IsWow64Process2: the process's machine type and the machine's native type (IMAGE_FILE_MACHINE_*).
    [LibraryImport("kernel32.dll", EntryPoint = "IsWow64Process2", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWow64Process2(nint process, out ushort processMachine, out ushort nativeMachine);

    // GetLogicalProcessorInformationEx: with a null buffer it fails with ERROR_INSUFFICIENT_BUFFER and stores the size.
    [LibraryImport("kernel32.dll", EntryPoint = "GetLogicalProcessorInformationEx", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLogicalProcessorInformationEx(int relationship, [Out] byte[]? buffer, ref uint returnedLength);
}
