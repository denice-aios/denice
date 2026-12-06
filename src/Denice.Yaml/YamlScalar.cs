// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Yaml;

/// <summary>A scalar: one value written plain or quoted.</summary>
/// <param name="Line">The 1-based line the scalar is on.</param>
/// <param name="Text">The scalar's text, unescaped.</param>
/// <param name="IsQuoted">Whether it was quoted, which makes it text whatever it reads as.</param>
public sealed record YamlScalar(int Line, string Text, bool IsQuoted) : YamlNode(Line)
{
    /// <inheritdoc />
    public override int LastLine => Line;
}
