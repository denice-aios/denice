// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using System.Text;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The <see cref="ISystemControl"/> owner: reads system values with libc's <c>sysctlbyname</c>. It is <c>internal</c>, made
/// only in the assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed partial class SystemControl : ISystemControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SystemControl"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal SystemControl()
    {
    }

    /// <inheritdoc />
    public int? ReadInt32(string name)
    {
        byte[] value = new byte[sizeof(int)];
        nuint length = (nuint)value.Length;
        return SysctlByName(name, value, ref length, 0, 0) == 0 && length == (nuint)value.Length
            ? BitConverter.ToInt32(value)
            : null;
    }

    /// <inheritdoc />
    // The first call measures the value, the second reads it; the value is NUL-terminated.
    public string? ReadString(string name)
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
