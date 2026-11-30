// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Posix;

/// <summary>
/// The macOS <see cref="IPlatformSystem"/>: the one owner of the system-information calls, reading the machine model
/// with <c>sysctlbyname("hw.model")</c> (the value the IOKit platform entry's <c>model</c> property holds). It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class PosixSystem : IPlatformSystem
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
        if (PosixNativeMethods.SysctlByName(name, null, ref length, 0, 0) != 0 || length == 0)
        {
            return null;
        }

        byte[] value = new byte[checked((int)length)];
        if (PosixNativeMethods.SysctlByName(name, value, ref length, 0, 0) != 0)
        {
            return null;
        }

        int end = Array.IndexOf(value, (byte)0, 0, (int)length);
        string text = Encoding.UTF8.GetString(value, 0, end < 0 ? (int)length : end);
        return text.Length == 0 ? null : text;
    }
}
