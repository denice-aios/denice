// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Yaml;

/// <summary>One entry of a mapping: its key, the line the key is on, and its value.</summary>
/// <param name="Line">The 1-based line the key is on.</param>
/// <param name="Key">The key.</param>
/// <param name="Value">The value.</param>
public sealed record YamlEntry(int Line, string Key, YamlNode Value);
