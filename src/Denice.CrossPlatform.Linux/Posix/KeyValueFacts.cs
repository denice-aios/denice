// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Posix;

/// <summary>
/// The keys and values of one kernel or system file (os-release, <c>/proc/cpuinfo</c>), each read as a fact: the value,
/// or Unknown with the reason, whether the file has no such key or the file itself could not be read.
/// </summary>
internal sealed class KeyValueFacts
{
    private readonly FrozenDictionary<string, string> _values;
    private readonly string _fileName;
    private readonly string? _unreadReason;

    private KeyValueFacts(FrozenDictionary<string, string> values, string fileName, string? unreadReason)
    {
        _values = values;
        _fileName = fileName;
        _unreadReason = unreadReason;
    }

    /// <summary>Builds the facts of one file from its read and its parser.</summary>
    /// <param name="file">The file's read.</param>
    /// <param name="fileName">The file's name, as the reasons say it.</param>
    /// <param name="parse">Parses the file's text into its keys and values; the first value of a key wins.</param>
    /// <returns>The file's facts.</returns>
    internal static KeyValueFacts From(MachineFact<string> file, string fileName, Func<string, IEnumerable<KeyValuePair<string, string>>> parse)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(parse);
        if (file.State != MachineFactState.Known)
        {
            return new KeyValueFacts(FrozenDictionary<string, string>.Empty, fileName, file.Reason ?? $"{fileName} could not be read.");
        }

        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in parse(file.Value!))
        {
            values.TryAdd(pair.Key, pair.Value);
        }

        return new KeyValueFacts(values.ToFrozenDictionary(StringComparer.Ordinal), fileName, null);
    }

    /// <summary>Gets one key's value.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The value, or Unknown with the reason there is none.</returns>
    internal MachineFact<string> Get(string key) => _unreadReason is not null
        ? MachineReads.Unknown<string>(_unreadReason)
        : MachineReads.Text(_values.GetValueOrDefault(key), $"{_fileName} has no {key}.");
}
