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

    private readonly SystemFiles _files;

    // Private constructor (Wall 1): only this class's own factories construct it.
    private LinuxSystem(SystemFiles files) => _files = files;

    /// <inheritdoc />
    public string? GetMachineModel()
    {
        MachineFact<string> model = _files.Read(ProductNamePath);
        return model.State == MachineFactState.Known ? model.Value : null;
    }

    /// <inheritdoc />
    public OperatingSystemReading ReadOperatingSystem()
    {
        KeyValueFacts release = OsRelease.Read(_files);
        return new OperatingSystemReading(
            OperatingSystemType.Linux,
            release.Get(OsRelease.Name),
            MachineReads.NotApplicable<string>(),
            release.Get(OsRelease.VersionCodename),
            release.Get(OsRelease.VersionId),
            release.Get(OsRelease.BuildId),
            MachineReads.NotApplicable<int>(),
            _files.Read(KernelReleasePath));
    }

    /// <inheritdoc />
    public ProcessorReading ReadProcessor()
    {
        KeyValueFacts cpu = CpuInfo.Read(_files);
        MachineFact<string> vendor = cpu.Get(CpuInfo.VendorId);
        CoreCounts counts = CpuTopology.Read(_files);
        return new ProcessorReading(
            _files.Read(KernelArchPath),
            vendor.State == MachineFactState.Known ? vendor : cpu.Get(CpuInfo.Implementer),
            cpu.Get(CpuInfo.ModelName),
            counts.PhysicalCores,
            counts.LogicalThreads,
            counts.CoresByClass);
    }

    /// <summary>Creates the Linux system information over the owned file reader.</summary>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create() => Create(new SystemFiles(CrossPlatformAdapters.Create().FileReader));

    /// <summary>Creates the Linux system information over the system files.</summary>
    /// <param name="files">Reads the kernel's and the distribution's files.</param>
    /// <returns>The system information, as its interface.</returns>
    internal static IPlatformSystem Create(SystemFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return new LinuxSystem(files);
    }
}
