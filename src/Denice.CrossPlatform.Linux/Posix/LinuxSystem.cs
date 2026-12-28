// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The Linux <see cref="IPlatformSystem"/>: every value is a file the kernel or the distribution publishes, read through
/// the registered system files (<see cref="ISystemFiles"/>), so it makes no native call. The machine model is the DMI
/// product name; the OS is os-release (<see cref="OsRelease"/>) and the kernel's <c>osrelease</c>; the processor is
/// <c>/proc/cpuinfo</c> (<see cref="CpuInfo"/>), the kernel's <c>arch</c> (the <c>uname -m</c> machine) and the sysfs
/// topology (<see cref="CpuTopology"/>). It reads each file; the files' formats are parsed by those types. It is
/// <c>internal</c> with an <c>internal</c> constructor and handed out only as its interface.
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
        MachineFact<string> model = ServiceLookup.Get<ISystemFiles>().Read(ProductNamePath);
        return model.State == MachineFactState.Known ? model.Value : null;
    }

    /// <inheritdoc />
    public OperatingSystemReading ReadOperatingSystem()
    {
        ISystemFiles files = ServiceLookup.Get<ISystemFiles>();
        KeyValueFacts release = KeyValueFacts.From(files.ReadFirst(OsRelease.EtcPath, OsRelease.UsrLibPath), OsRelease.FileName, OsRelease.Parse);
        return new OperatingSystemReading(
            OperatingSystemType.Linux,
            release.Get(OsRelease.Name),
            MachineFact.NotApplicable<string>(),
            release.Get(OsRelease.VersionCodename),
            release.Get(OsRelease.VersionId),
            release.Get(OsRelease.BuildId),
            MachineFact.NotApplicable<int>(),
            files.Read(KernelReleasePath));
    }

    /// <inheritdoc />
    public ProcessorReading ReadProcessor()
    {
        ISystemFiles files = ServiceLookup.Get<ISystemFiles>();
        KeyValueFacts cpu = KeyValueFacts.From(files.Read(CpuInfo.Path), CpuInfo.Path, CpuInfo.Parse);
        MachineFact<string> vendor = cpu.Get(CpuInfo.VendorId);
        CoreCounts counts = ReadCores(files);
        return new ProcessorReading(
            files.Read(KernelArchPath),
            vendor.State == MachineFactState.Known ? vendor : cpu.Get(CpuInfo.Implementer),
            cpu.Get(CpuInfo.ModelName),
            counts.PhysicalCores,
            counts.LogicalThreads,
            counts.CoresByClass);
    }

    // The processor's cores from the sysfs topology, or Unknown with the reason when it cannot be read.
    private static CoreCounts ReadCores(ISystemFiles files)
    {
        MachineFact<string> onlineFile = files.Read(CpuTopology.OnlinePath);
        if (onlineFile.State != MachineFactState.Known)
        {
            return CoreCounts.Unknown(onlineFile.Reason!);
        }

        if (CpuTopology.ParseCpuList(onlineFile.Value!) is not { Count: > 0 } online)
        {
            return CoreCounts.Unknown($"{CpuTopology.OnlinePath} is not a CPU list: {onlineFile.Value}");
        }

        Func<int, int>? kindOf = HybridKinds(files) ?? CapacityKinds(files, online);
        Dictionary<string, ProcessorCore> cores = new(StringComparer.Ordinal);
        foreach (int cpu in online)
        {
            MachineFact<string> package = files.Read(CpuTopology.CpuPath(cpu, "topology/physical_package_id"));
            MachineFact<string> coreId = files.Read(CpuTopology.CpuPath(cpu, "topology/core_id"));
            if (package.State != MachineFactState.Known || coreId.State != MachineFactState.Known)
            {
                return CoreCounts.Unknown((package.Reason ?? coreId.Reason)!);
            }

            string key = package.Value + "/" + coreId.Value;
            int kind = kindOf?.Invoke(cpu) ?? CpuTopology.OneKind;
            cores[key] = cores.TryGetValue(key, out ProcessorCore core) ? core with { Threads = core.Threads + 1 } : new ProcessorCore(kind, 1);
        }

        return CoreCounts.FromCores(cores.Values);
    }

    // An Intel hybrid processor lists its efficiency and performance logical processors; any other has no such lists.
    private static Func<int, int>? HybridKinds(ISystemFiles files)
    {
        MachineFact<string> atom = files.Read(CpuTopology.AtomCpusPath);
        MachineFact<string> core = files.Read(CpuTopology.CoreCpusPath);
        if (atom.State != MachineFactState.Known || core.State != MachineFactState.Known
            || CpuTopology.ParseCpuList(atom.Value!) is not { } atomCpus || CpuTopology.ParseCpuList(core.Value!) is null)
        {
            return null;
        }

        return cpu => atomCpus.Contains(cpu) ? CpuTopology.AtomKind : CpuTopology.CoreKind;
    }

    // An ARM processor with more than one kind of core gives each logical processor its capacity; a processor where
    // any capacity is missing is taken as one kind.
    private static Func<int, int>? CapacityKinds(ISystemFiles files, SortedSet<int> online)
    {
        Dictionary<int, int> capacities = [];
        foreach (int cpu in online)
        {
            MachineFact<string> capacity = files.Read(CpuTopology.CpuPath(cpu, "cpu_capacity"));
            if (capacity.State != MachineFactState.Known
                || !int.TryParse(capacity.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                return null;
            }

            capacities[cpu] = value;
        }

        return cpu => capacities[cpu];
    }
}
