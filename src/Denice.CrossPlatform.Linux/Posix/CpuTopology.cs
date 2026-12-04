// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The processor's cores from the kernel's sysfs topology: each online logical processor
/// (<c>/sys/devices/system/cpu/online</c>) belongs to the physical core its package and <c>core_id</c> name. A core's
/// kind is its hybrid membership on an Intel hybrid processor (<c>/sys/devices/cpu_atom/cpus</c> below
/// <c>/sys/devices/cpu_core/cpus</c>), else its <c>cpu_capacity</c> on ARM, else one kind for all.
/// </summary>
internal static class CpuTopology
{
    /// <summary>The online logical processors, as a CPU list (<c>0-3,8</c>).</summary>
    internal const string OnlinePath = "/sys/devices/system/cpu/online";

    /// <summary>The Intel hybrid efficiency (Atom) logical processors, as a CPU list.</summary>
    internal const string AtomCpusPath = "/sys/devices/cpu_atom/cpus";

    /// <summary>The Intel hybrid performance (Core) logical processors, as a CPU list.</summary>
    internal const string CoreCpusPath = "/sys/devices/cpu_core/cpus";

    private const int OneKind = 0;
    private const int AtomKind = 0;
    private const int CoreKind = 1;

    /// <summary>Gets the path of one logical processor's sysfs file.</summary>
    /// <param name="cpu">The logical processor's number.</param>
    /// <param name="file">The file under its directory, such as <c>topology/core_id</c>.</param>
    /// <returns>The file's path.</returns>
    internal static string CpuPath(int cpu, string file) =>
        string.Create(CultureInfo.InvariantCulture, $"/sys/devices/system/cpu/cpu{cpu}/{file}");

    /// <summary>Reads the processor's cores.</summary>
    /// <param name="files">The system files.</param>
    /// <returns>The core counts, or Unknown with the reason when the topology cannot be read.</returns>
    internal static CoreCounts Read(SystemFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);
        MachineFact<string> onlineFile = files.Read(OnlinePath);
        if (onlineFile.State != MachineFactState.Known)
        {
            return CoreCounts.Unknown(onlineFile.Reason!);
        }

        if (ParseCpuList(onlineFile.Value!) is not { Count: > 0 } online)
        {
            return CoreCounts.Unknown($"{OnlinePath} is not a CPU list: {onlineFile.Value}");
        }

        Func<int, int>? kindOf = HybridKinds(files) ?? CapacityKinds(files, online);
        Dictionary<string, ProcessorCore> cores = new(StringComparer.Ordinal);
        foreach (int cpu in online)
        {
            MachineFact<string> package = files.Read(CpuPath(cpu, "topology/physical_package_id"));
            MachineFact<string> coreId = files.Read(CpuPath(cpu, "topology/core_id"));
            if (package.State != MachineFactState.Known || coreId.State != MachineFactState.Known)
            {
                return CoreCounts.Unknown((package.Reason ?? coreId.Reason)!);
            }

            string key = package.Value + "/" + coreId.Value;
            int kind = kindOf?.Invoke(cpu) ?? OneKind;
            cores[key] = cores.TryGetValue(key, out ProcessorCore core) ? core with { Threads = core.Threads + 1 } : new ProcessorCore(kind, 1);
        }

        return CoreCounts.FromCores(cores.Values);
    }

    /// <summary>Parses a kernel CPU list (<c>0-3,8,10-11</c>).</summary>
    /// <param name="text">The list's text.</param>
    /// <returns>The logical processors, or <see langword="null"/> when the text is not a CPU list.</returns>
    internal static SortedSet<int>? ParseCpuList(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        SortedSet<int> cpus = [];
        foreach (string range in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] ends = range.Split('-');
            if (ends.Length > 2 || !TryParseCpu(ends[0], out int first))
            {
                return null;
            }

            int last = first;
            if (ends.Length == 2 && (!TryParseCpu(ends[1], out last) || last < first))
            {
                return null;
            }

            for (int cpu = first; cpu <= last; cpu++)
            {
                cpus.Add(cpu);
            }
        }

        return cpus;
    }

    // An Intel hybrid processor lists its efficiency and performance logical processors; any other has no such lists.
    private static Func<int, int>? HybridKinds(SystemFiles files)
    {
        MachineFact<string> atom = files.Read(AtomCpusPath);
        MachineFact<string> core = files.Read(CoreCpusPath);
        if (atom.State != MachineFactState.Known || core.State != MachineFactState.Known
            || ParseCpuList(atom.Value!) is not { } atomCpus || ParseCpuList(core.Value!) is null)
        {
            return null;
        }

        return cpu => atomCpus.Contains(cpu) ? AtomKind : CoreKind;
    }

    // An ARM processor with more than one kind of core gives each logical processor its capacity; a processor where
    // any capacity is missing is taken as one kind.
    private static Func<int, int>? CapacityKinds(SystemFiles files, SortedSet<int> online)
    {
        Dictionary<int, int> capacities = [];
        foreach (int cpu in online)
        {
            MachineFact<string> capacity = files.Read(CpuPath(cpu, "cpu_capacity"));
            if (capacity.State != MachineFactState.Known
                || !int.TryParse(capacity.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                return null;
            }

            capacities[cpu] = value;
        }

        return cpu => capacities[cpu];
    }

    private static bool TryParseCpu(string text, out int cpu) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out cpu);
}
