// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.Yaml;

/// <summary>
/// The keys of one mapping as it is read, block or flow: each key is checked and may appear once (YAML 1.2.2 §3.2.1.1:
/// mapping keys are unique).
/// </summary>
internal sealed class MappingKeys
{
    private readonly Dictionary<string, int> _lineOfKey = new(StringComparer.Ordinal);

    /// <summary>Adds a key read on a line.</summary>
    /// <param name="key">The key.</param>
    /// <param name="isQuoted">Whether the key was quoted (a quoted key may start with any character).</param>
    /// <param name="line">The 1-based line the key is on.</param>
    /// <exception cref="YamlException">The key is empty, starts with an indicator, or is already in the mapping.</exception>
    internal void Add(string key, bool isQuoted, int line)
    {
        if (key.Length == 0)
        {
            throw new YamlException(line, "A key is missing before ':'.");
        }

        string? indicator = isQuoted ? null : YamlScalars.ReservedIndicatorProblem(key);
        if (indicator is not null)
        {
            throw new YamlException(line, LineMessage.Sentence(indicator));
        }

        if (!_lineOfKey.TryAdd(key, line))
        {
            throw new YamlException(line, $"“{key}” is already on line {_lineOfKey[key]}. A key appears once.");
        }
    }
}
