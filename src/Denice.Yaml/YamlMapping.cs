// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Denice.Yaml;

/// <summary>A mapping: its entries in the order written. Every key is different.</summary>
/// <param name="Line">The 1-based line the mapping starts on.</param>
/// <param name="Entries">The entries in the order written.</param>
public sealed record YamlMapping(int Line, IReadOnlyList<YamlEntry> Entries) : YamlNode(Line)
{
    /// <inheritdoc />
    public override int LastLine => Entries.Count == 0 ? Line : Entries[^1].Value.LastLine;

    /// <summary>Finds the entry with a key.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The entry, or <see langword="null"/> when the mapping has no such key.</returns>
    public YamlEntry? Find(string key) => Entries.FirstOrDefault(entry => string.Equals(entry.Key, key, StringComparison.Ordinal));
}
