// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Posix;

/// <summary>
/// The macOS <see cref="IPlatformSystem"/>: reads every value with <c>sysctlbyname</c> through its native owner,
/// <see cref="ISystemControl"/>: the machine model (<c>hw.model</c>, the value the IOKit platform entry's <c>model</c> property
/// holds), the OS version, build and Darwin kernel, and the processor's architecture, vendor, brand, cores, threads and
/// kinds of core. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class PosixSystem : IPlatformSystem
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

    /// <summary>
    /// Initializes a new instance of the <see cref="PosixSystem"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal PosixSystem()
    {
    }

    /// <inheritdoc />
    public string? GetMachineModel() => ReadString(MachineModelName);

    /// <inheritdoc />
    public OperatingSystemReading ReadOperatingSystem() => new(
        OperatingSystemType.MacOS,
        new MachineFact<string>(MacOSName),
        MachineFact.NotApplicable<string>(),
        MachineFact.NotApplicable<string>(),
        TextFact(ProductVersionName),
        TextFact(OsVersionName),
        MachineFact.NotApplicable<int>(),
        TextFact(OsReleaseName));

    /// <inheritdoc />
    public ProcessorReading ReadProcessor()
    {
        MachineFact<int> physicalCores = NumberFact(PhysicalCpuName);
        return new ProcessorReading(
            ReadInt32(Arm64Name) is { } arm64
                ? new MachineFact<string>(arm64.ToString(CultureInfo.InvariantCulture))
                : MachineFact.Unknown<string>(NoValue(Arm64Name)),
            TextFact(CpuVendorName),
            TextFact(CpuBrandName),
            physicalCores,
            NumberFact(LogicalCpuName),
            CoresByClass(physicalCores));
    }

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
            : MachineFact.Unknown<ImmutableArray<int>>(physicalCores.Reason!);
    }

    private static MachineFact<string> TextFact(string name) => MachineFact.Text(ReadString(name), NoValue(name));

    private static MachineFact<int> NumberFact(string name) => MachineFact.Number(ReadInt32(name), NoValue(name));

    private static string NoValue(string name) => $"macOS gives no value for sysctl {name}.";

    private static int? ReadInt32(string name) => ServiceLookup.Get<ISystemControl>().ReadInt32(name);

    private static string? ReadString(string name) => ServiceLookup.Get<ISystemControl>().ReadString(name);
}
