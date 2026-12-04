// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;

namespace Denice.Yaml;

/// <summary>A list: its items in order.</summary>
/// <param name="Line">The 1-based line the list starts on.</param>
/// <param name="Items">The items in order.</param>
public sealed record YamlSequence(int Line, IReadOnlyList<YamlNode> Items) : YamlNode(Line)
{
    /// <inheritdoc />
    public override int LastLine => Items.Count == 0 ? Line : Items[^1].LastLine;
}
