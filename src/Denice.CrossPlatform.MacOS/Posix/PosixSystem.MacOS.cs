// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Posix;

/// <summary>
/// The macOS <see cref="IPlatformSystem"/>: the one owner of the system-information calls, reading the machine model
/// with <c>sysctlbyname("hw.model")</c> (the value the IOKit platform entry's <c>model</c> property holds). It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class PosixSystem : IPlatformSystem
{
    private const string MachineModelName = "hw.model";

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private PosixSystem()
    {
    }

    /// <inheritdoc />
    public string? GetMachineModel() => ReadString(MachineModelName);

    /// <summary>Creates the macOS system information.</summary>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create() => new PosixSystem();

    // A string sysctl: the first call measures it, the second reads it; the value is NUL-terminated.
    private static string? ReadString(string name)
    {
        nuint length = 0;
        if (SysctlByName(name, null, ref length, 0, 0) != 0 || length == 0)
        {
            return null;
        }

        byte[] value = new byte[checked((int)length)];
        if (SysctlByName(name, value, ref length, 0, 0) != 0)
        {
            return null;
        }

        int end = Array.IndexOf(value, (byte)0, 0, (int)length);
        string text = Encoding.UTF8.GetString(value, 0, end < 0 ? (int)length : end);
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Reads a system value by name (<c>sysctlbyname(3)</c>). With a <see langword="null"/> buffer it stores the value's
    /// size in <paramref name="length"/>; otherwise it copies up to <paramref name="length"/> bytes and stores the count.
    /// </summary>
    /// <param name="name">The sysctl name (for example <c>hw.model</c>).</param>
    /// <param name="value">The buffer, or <see langword="null"/> to measure.</param>
    /// <param name="length">The buffer size on entry; the value size on return.</param>
    /// <param name="newValue">The new value to set; zero to read only.</param>
    /// <param name="newLength">The new value's size; zero to read only.</param>
    /// <returns>Zero on success, or -1 with <c>errno</c> set.</returns>
    [LibraryImport("libc", EntryPoint = "sysctlbyname", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SysctlByName(string name, [Out] byte[]? value, ref nuint length, nint newValue, nuint newLength);
}
