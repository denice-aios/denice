// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Yaml;

/// <summary>An empty value: a key followed by nothing, as in <c>- end:</c>.</summary>
/// <param name="Line">The 1-based line of its key.</param>
public sealed record YamlEmpty(int Line) : YamlNode(Line)
{
    /// <inheritdoc />
    public override int LastLine => Line;
}
