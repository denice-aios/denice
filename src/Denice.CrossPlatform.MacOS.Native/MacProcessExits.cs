// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The macOS <see cref="IProcessExits"/>: a kernel queue (<c>kqueue</c>) with the process's exit event
/// (<c>EVFILT_PROC</c>, <c>NOTE_EXIT</c> with <c>NOTE_EXITSTATUS</c>), waited on with <c>kevent</c> until the kernel delivers
/// it with the process's wait status (given only to the process's parent, as Denice is of Chromium's graphics process; any
/// other process is watched for its exit alone). A process that has
/// already ended is refused with <c>ESRCH</c>, which ends the wait at once. The owner of libSystem's <c>kqueue</c>,
/// <c>kevent</c> and <c>close</c>, in the native assembly: the native owner table names it. Made only in the assembly's Register
/// method.
/// </summary>
internal sealed partial class MacProcessExits : IProcessExits
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    // sys/event.h: the process filter, its exit note, and the flags that add the event once and mark an error in it.
    private const short ProcessFilter = -5;
    private const uint ExitNote = 0x80000000;
    private const uint ExitStatusNote = 0x04000000;
    private const ushort Add = 0x0001;
    private const ushort OneShot = 0x0010;
    private const ushort Error = 0x4000;

    // sys/errno.h: no such process; interrupted call; permission denied.
    private const int NoSuchProcess = 3;
    private const int Interrupted = 4;
    private const int PermissionDenied = 13;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacProcessExits"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal MacProcessExits()
    {
    }

    /// <inheritdoc />
    public uint? WaitForExit(int processId)
    {
        int queue = KernelQueue();
        if (queue < 0)
        {
            throw new InvalidOperationException($"kqueue failed with errno {Marshal.GetLastPInvokeError()}.");
        }

        try
        {
            var change = new KernelEvent { Ident = (nuint)processId, Filter = ProcessFilter, Flags = Add | OneShot, FilterFlags = ExitNote | ExitStatusNote };
            while (true)
            {
                int count = WaitEvent(queue, in change, 1, out KernelEvent received, 1, 0);
                int error = count < 0 ? Marshal.GetLastPInvokeError() : ErrorIn(received);
                if (count == 0 || error == Interrupted)
                {
                    continue;
                }

                if (error == NoSuchProcess)
                {
                    return null;
                }

                // The kernel gives the wait status only to the process's parent: any other watches its exit alone.
                if (error == PermissionDenied && (change.FilterFlags & ExitStatusNote) != 0)
                {
                    change.FilterFlags = ExitNote;
                    continue;
                }

                if (error == 0)
                {
                    return ExitCodeIn(received);
                }

                throw new InvalidOperationException($"kevent failed with errno {error}.");
            }
        }
        finally
        {
            _ = Close(queue);
        }
    }

    // The exit code in the event's wait status (sys/wait.h): given only when the process exited, not when a signal ended it.
    private static uint? ExitCodeIn(KernelEvent received)
    {
        long status = received.Data;
        return (received.FilterFlags & ExitStatusNote) != 0 && (status & 0x7f) == 0 ? (uint)((status >> 8) & 0xff) : null;
    }

    // The errno an event marked as an error carries, or zero.
    private static int ErrorIn(KernelEvent received) => (received.Flags & Error) != 0 ? (int)received.Data : 0;

    [LibraryImport(LibSystem, EntryPoint = "kqueue", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int KernelQueue();

    // kevent(2) with no timeout: registers the change and blocks until an event (or the change's error) arrives.
    [LibraryImport(LibSystem, EntryPoint = "kevent", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int WaitEvent(int queue, in KernelEvent changes, int changeCount, out KernelEvent events, int eventCount, nint timeout);

    [LibraryImport(LibSystem, EntryPoint = "close", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Close(int descriptor);

    /// <summary>sys/event.h's <c>struct kevent</c> on 64-bit macOS: 32 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct KernelEvent
    {
        /// <summary>The event's identifier: the process id.</summary>
        public nuint Ident;

        /// <summary>The filter.</summary>
        public short Filter;

        /// <summary>The action flags.</summary>
        public ushort Flags;

        /// <summary>The filter's flags: the notes asked for.</summary>
        public uint FilterFlags;

        /// <summary>The filter's data: the errno of an event marked as an error, or the process's wait status.</summary>
        public nint Data;

        /// <summary>The caller's own value, unused.</summary>
        public nint UserData;
    }
}
