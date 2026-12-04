// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Posix;

/// <summary>
/// The macOS <see cref="IPlatformSystem"/>: the one owner of the system-information calls, reading every value with
/// <c>sysctlbyname</c>: the machine model (<c>hw.model</c>, the value the IOKit platform entry's <c>model</c> property
/// holds), the OS version, build and Darwin kernel, and the processor's architecture, vendor, brand, cores, threads and
/// kinds of core. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed partial class PosixSystem : IPlatformSystem
{
    private const string MachineModelName = "hw.model";
    private const string MacOSName = "macOS";
    private const string ProductVersionName = "kern.osproductversion";
    private const string OsVersionName = "kern.osversion";
    private const string OsReleaseName = "kern.osrelease";
    private const string Arm64Name = "hw.optional.arm64";
    private const string CpuVendorName = "machdep.cpu.vendor";
    private const string CpuBrandName = "machdep.cpu.brand_string";
    private const string PhysicalCpuName = "hw.physicalcpu";
    private const string LogicalCpuName = "hw.logicalcpu";
    private const string PerformanceCoresName = "hw.perflevel0.physicalcpu";
    private const string EfficiencyCoresName = "hw.perflevel1.physicalcpu";

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private PosixSystem()
    {
    }

    /// <inheritdoc />
    public string? GetMachineModel() => ReadString(MachineModelName);

    /// <inheritdoc />
    public OperatingSystemReading ReadOperatingSystem() => new(
        OperatingSystemType.MacOS,
        new MachineFact<string>(MacOSName),
        MachineReads.NotApplicable<string>(),
        MachineReads.NotApplicable<string>(),
        TextFact(ProductVersionName),
        TextFact(OsVersionName),
        MachineReads.NotApplicable<int>(),
        TextFact(OsReleaseName));

    /// <inheritdoc />
    public ProcessorReading ReadProcessor()
    {
        MachineFact<int> physicalCores = NumberFact(PhysicalCpuName);
        return new ProcessorReading(
            ReadInt32(Arm64Name) is { } arm64
                ? new MachineFact<string>(arm64.ToString(CultureInfo.InvariantCulture))
                : MachineReads.Unknown<string>(NoValue(Arm64Name)),
            TextFact(CpuVendorName),
            TextFact(CpuBrandName),
            physicalCores,
            NumberFact(LogicalCpuName),
            CoresByClass(physicalCores));
    }

    /// <summary>Creates the macOS system information.</summary>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create() => new PosixSystem();

    // The kinds of core: an Apple chip counts its efficiency (perflevel1) and performance (perflevel0) cores; a Mac with
    // no second performance level has one kind, all its physical cores.
    private static MachineFact<ImmutableArray<int>> CoresByClass(MachineFact<int> physicalCores)
    {
        if (ReadInt32(PerformanceCoresName) is { } performance && ReadInt32(EfficiencyCoresName) is { } efficiency)
        {
            return new MachineFact<ImmutableArray<int>>([efficiency, performance]);
        }

        return physicalCores.State == MachineFactState.Known
            ? new MachineFact<ImmutableArray<int>>([physicalCores.Value])
            : MachineReads.Unknown<ImmutableArray<int>>(physicalCores.Reason!);
    }

    private static MachineFact<string> TextFact(string name) => MachineReads.Text(ReadString(name), NoValue(name));

    private static MachineFact<int> NumberFact(string name) => MachineReads.Number(ReadInt32(name), NoValue(name));

    private static string NoValue(string name) => $"macOS gives no value for sysctl {name}.";

    // A 32-bit integer sysctl, or null when the name is absent (such as hw.optional.arm64 on an Intel Mac).
    private static int? ReadInt32(string name)
    {
        byte[] value = new byte[sizeof(int)];
        nuint length = (nuint)value.Length;
        return SysctlByName(name, value, ref length, 0, 0) == 0 && length == (nuint)value.Length
            ? BitConverter.ToInt32(value)
            : null;
    }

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
