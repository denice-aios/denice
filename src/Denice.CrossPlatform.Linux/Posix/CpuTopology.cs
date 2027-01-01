// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The processor's cores in the kernel's sysfs topology, which the Linux system service reads: each online logical processor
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

    /// <summary>The kind of every core of a processor with one kind of core.</summary>
    internal const int OneKind = 0;

    /// <summary>The kind of an Intel hybrid efficiency (Atom) core.</summary>
    internal const int AtomKind = 0;

    /// <summary>The kind of an Intel hybrid performance (Core) core.</summary>
    internal const int CoreKind = 1;

    /// <summary>Gets the path of one logical processor's sysfs file.</summary>
    /// <param name="cpu">The logical processor's number.</param>
    /// <param name="file">The file under its directory, such as <c>topology/core_id</c>.</param>
    /// <returns>The file's path.</returns>
    internal static string CpuPath(int cpu, string file) =>
        string.Create(CultureInfo.InvariantCulture, $"/sys/devices/system/cpu/cpu{cpu}/{file}");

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

    private static bool TryParseCpu(string text, out int cpu) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out cpu);
}
