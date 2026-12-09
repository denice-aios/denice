// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows <see cref="IProcessExits"/>: the process's handle, opened to be waited on (<c>OpenProcess</c> with
/// <c>SYNCHRONIZE</c> and the right to read its exit code), which is signalled when the process ends
/// (<c>WaitForSingleObject</c>), then its exit code (<c>GetExitCodeProcess</c>). A process that has already
/// ended and been released has no id to open (<c>ERROR_INVALID_PARAMETER</c>), which ends the wait at once. The owner of
/// kernel32's <c>OpenProcess</c>, <c>WaitForSingleObject</c>, <c>GetExitCodeProcess</c> and <c>CloseHandle</c>. Made only in the assembly's Register
/// method.
/// </summary>
internal sealed partial class WindowsProcessExits : IProcessExits
{
    // winnt.h: the rights to wait on the process and to read its exit code.
    private const uint Synchronize = 0x00100000;
    private const uint QueryLimitedInformation = 0x00001000;

    // winbase.h: wait without a limit; the object is signalled; the wait failed.
    private const uint Infinite = 0xFFFFFFFF;
    private const uint Signalled = 0;
    private const uint Failed = 0xFFFFFFFF;

    // winerror.h: no process has the id.
    private const int InvalidParameter = 87;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsProcessExits"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal WindowsProcessExits()
    {
    }

    /// <inheritdoc />
    public uint? WaitForExit(int processId)
    {
        nint process = OpenProcess(Synchronize | QueryLimitedInformation, 0, (uint)processId);
        if (process == 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == InvalidParameter)
            {
                return null;
            }

            throw new InvalidOperationException($"OpenProcess failed with error {error}.");
        }

        try
        {
            uint waited = WaitForSingleObject(process, Infinite);
            if (waited != Signalled)
            {
                throw new InvalidOperationException(waited == Failed
                    ? $"WaitForSingleObject failed with error {Marshal.GetLastPInvokeError()}."
                    : $"WaitForSingleObject returned {waited}.");
            }

            return GetExitCodeProcess(process, out uint code) != 0
                ? code
                : throw new InvalidOperationException($"GetExitCodeProcess failed with error {Marshal.GetLastPInvokeError()}.");
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint OpenProcess(uint access, int inherit, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "WaitForSingleObject", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll", EntryPoint = "GetExitCodeProcess", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetExitCodeProcess(nint handle, out uint code);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CloseHandle(nint handle);
}
