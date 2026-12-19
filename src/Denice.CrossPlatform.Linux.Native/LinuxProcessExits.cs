// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The Linux <see cref="IProcessExits"/>: a process file descriptor (<c>pidfd_open</c>, Linux 5.3), which becomes readable
/// when the process ends, waited on with <c>poll</c>. A process that has already ended is refused with <c>ESRCH</c>,
/// which ends the wait at once. Once it has ended, its exit code is read without collecting it (<c>waitid</c> on the
/// descriptor with <c>WNOWAIT</c>, so Chromium still collects its own child); a process already collected, or ended by a
/// signal, gives none. glibc names <c>pidfd_open</c> only from 2.36, so it is made with <c>syscall</c>. The owner of libc's
/// <c>syscall</c>, <c>poll</c>, <c>waitid</c> and <c>close</c>, so it lives in this native assembly, behind the shared desktop
/// core's interface. Made only in the assembly's Register method.
/// </summary>
internal sealed partial class LinuxProcessExits : IProcessExits
{
    // asm-generic/unistd.h: pidfd_open's number, the same on x86-64 and arm64.
    private const nint PidfdOpen = 434;

    // poll.h: readable.
    private const short Readable = 0x0001;

    // sys/wait.h: wait on a process descriptor; for a process that has ended; leave it to be collected.
    private const int ByDescriptor = 3;
    private const int Exited = 4;
    private const int LeaveWaitable = 0x01000000;

    // signal.h: the child exited (rather than being ended by a signal).
    private const int ChildExited = 1;

    // errno.h: no such process; interrupted call.
    private const int NoSuchProcess = 3;
    private const int Interrupted = 4;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinuxProcessExits"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal LinuxProcessExits()
    {
    }

    /// <inheritdoc />
    public uint? WaitForExit(int processId)
    {
        int descriptor = (int)SystemCall(PidfdOpen, processId, 0);
        if (descriptor < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == NoSuchProcess)
            {
                return null;
            }

            throw new InvalidOperationException($"pidfd_open failed with errno {error}.");
        }

        try
        {
            var watched = new PollEntry { Descriptor = descriptor, Events = Readable };
            while (Poll(ref watched, 1, -1) < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error != Interrupted)
                {
                    throw new InvalidOperationException($"poll failed with errno {error}.");
                }
            }

            return WaitInfo(ByDescriptor, descriptor, out ChildInfo info, Exited | LeaveWaitable) == 0 && info.Code == ChildExited
                ? (uint)info.Status
                : null;
        }
        finally
        {
            _ = Close(descriptor);
        }
    }

    // syscall(2) for pidfd_open(pid, flags): the process's descriptor, or -1 with errno set.
    [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial nint SystemCall(nint number, int processId, uint flags);

    // poll(2) with no timeout: blocks until the descriptor is ready.
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Poll(ref PollEntry entries, nuint count, int timeout);

    // waitid(2): the ended process's details, left to be collected by its parent.
    [LibraryImport("libc", EntryPoint = "waitid", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int WaitInfo(int idType, int id, out ChildInfo info, int options);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Close(int descriptor);

    /// <summary>poll.h's <c>struct pollfd</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct PollEntry
    {
        /// <summary>The descriptor.</summary>
        public int Descriptor;

        /// <summary>The events asked for.</summary>
        public short Events;

        /// <summary>The events that happened.</summary>
        public short Returned;
    }

    /// <summary>signal.h's <c>siginfo_t</c> for a child on 64-bit Linux: 128 bytes, the child's fields from byte 16.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 128)]
    private struct ChildInfo
    {
        /// <summary>How the child ended: <c>CLD_EXITED</c>, or a signal's code.</summary>
        [FieldOffset(8)]
        public int Code;

        /// <summary>The exit code of a child that exited, or the signal that ended it.</summary>
        [FieldOffset(24)]
        public int Status;
    }
}
