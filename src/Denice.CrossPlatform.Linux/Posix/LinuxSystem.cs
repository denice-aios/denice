// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The Linux <see cref="IPlatformSystem"/>: every value is a file the kernel or the distribution publishes, read through
/// the owned file reader, so it makes no native call. The machine model is the DMI product name; the OS is os-release
/// and the kernel's <c>osrelease</c>; the processor is <c>/proc/cpuinfo</c>, the kernel's <c>arch</c> (the
/// <c>uname -m</c> machine) and the sysfs topology. It is <c>internal</c> with a <c>private</c> constructor and handed
/// out only as its interface.
/// </summary>
internal sealed class LinuxSystem : IPlatformSystem
{
    /// <summary>The kernel's DMI product name file.</summary>
    internal const string ProductNamePath = "/sys/devices/virtual/dmi/id/product_name";

    /// <summary>The kernel's release file (the <c>uname -r</c> release).</summary>
    internal const string KernelReleasePath = "/proc/sys/kernel/osrelease";

    /// <summary>The kernel's architecture file (the <c>uname -m</c> machine).</summary>
    internal const string KernelArchPath = "/proc/sys/kernel/arch";

    /// <summary>
    /// Initializes a new instance of the <see cref="LinuxSystem"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal LinuxSystem()
    {
    }

    /// <inheritdoc />
    public string? GetMachineModel()
    {
        MachineFact<string> model = SystemFiles.Read(ProductNamePath);
        return model.State == MachineFactState.Known ? model.Value : null;
    }

    /// <inheritdoc />
    public OperatingSystemReading ReadOperatingSystem()
    {
        KeyValueFacts release = OsRelease.Read();
        return new OperatingSystemReading(
            OperatingSystemType.Linux,
            release.Get(OsRelease.Name),
            MachineReads.NotApplicable<string>(),
            release.Get(OsRelease.VersionCodename),
            release.Get(OsRelease.VersionId),
            release.Get(OsRelease.BuildId),
            MachineReads.NotApplicable<int>(),
            SystemFiles.Read(KernelReleasePath));
    }

    /// <inheritdoc />
    public ProcessorReading ReadProcessor()
    {
        KeyValueFacts cpu = CpuInfo.Read();
        MachineFact<string> vendor = cpu.Get(CpuInfo.VendorId);
        CoreCounts counts = CpuTopology.Read();
        return new ProcessorReading(
            SystemFiles.Read(KernelArchPath),
            vendor.State == MachineFactState.Known ? vendor : cpu.Get(CpuInfo.Implementer),
            cpu.Get(CpuInfo.ModelName),
            counts.PhysicalCores,
            counts.LogicalThreads,
            counts.CoresByClass);
    }
}
