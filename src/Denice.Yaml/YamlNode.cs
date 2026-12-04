// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Yaml;

/// <summary>
/// One node of a strict YAML document, with the line it starts on. A node is a <see cref="YamlScalar"/>, a
/// <see cref="YamlEmpty"/> value (a key with nothing after it), a <see cref="YamlSequence"/> or a
/// <see cref="YamlMapping"/>.
/// </summary>
/// <param name="Line">The 1-based line the node starts on.</param>
public abstract record YamlNode(int Line)
{
    /// <summary>Gets the 1-based line the node's last part is on.</summary>
    public abstract int LastLine { get; }
}
