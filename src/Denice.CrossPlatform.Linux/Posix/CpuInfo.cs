// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The kernel's processor file, <c>/proc/cpuinfo</c>: one block per logical processor, each line <c>key\t: value</c>.
/// The first processor's values are the processor's: on Intel and AMD its <c>vendor_id</c> and <c>model name</c>; on ARM
/// its <c>CPU implementer</c> code (<c>0x41</c>), and usually no model name.
/// </summary>
internal static class CpuInfo
{
    /// <summary>The kernel's processor file.</summary>
    internal const string Path = "/proc/cpuinfo";

    /// <summary>The Intel and AMD CPUID vendor, such as <c>AuthenticAMD</c>.</summary>
    internal const string VendorId = "vendor_id";

    /// <summary>The brand string, such as <c>AMD EPYC 7V12 64-Core Processor</c>.</summary>
    internal const string ModelName = "model name";

    /// <summary>The ARM implementer code, such as <c>0x41</c>.</summary>
    internal const string Implementer = "CPU implementer";

    /// <summary>Reads the processor file's keys.</summary>
    /// <param name="files">The system files.</param>
    /// <returns>The first processor's keys, each as a fact.</returns>
    internal static KeyValueFacts Read(SystemFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return KeyValueFacts.From(files.Read(Path), Path, Parse);
    }

    /// <summary>Parses <c>/proc/cpuinfo</c> text into its keys and values.</summary>
    /// <param name="text">The file's text.</param>
    /// <returns>Each key and its value, in file order (the first processor first).</returns>
    internal static IEnumerable<KeyValuePair<string, string>> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<KeyValuePair<string, string>> pairs = [];
        foreach (string line in text.Split('\n'))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                pairs.Add(new KeyValuePair<string, string>(line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
        }

        return pairs;
    }
}
