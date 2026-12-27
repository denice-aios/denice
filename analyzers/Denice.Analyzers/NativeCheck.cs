// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>One check <see cref="NativeDefinition.Explain"/> asked.</summary>
internal sealed class NativeCheck
{
    /// <summary>Initializes a new instance of the <see cref="NativeCheck"/> class.</summary>
    /// <param name="name">The check (<c>IsRawValue</c>, <c>HasRawField</c>...).</param>
    /// <param name="result">Its result.</param>
    /// <param name="source">What it was read from: the field or attribute that answered it, or empty.</param>
    internal NativeCheck(string name, bool result, string source)
    {
        Name = name;
        Result = result;
        Source = source;
    }

    /// <summary>Gets the check's name.</summary>
    internal string Name { get; }

    /// <summary>Gets a value indicating whether the check found what it looks for.</summary>
    internal bool Result { get; }

    /// <summary>Gets what the check was read from: the field or attribute that answered it, or empty.</summary>
    internal string Source { get; }

    /// <inheritdoc/>
    public override string ToString() => Name + ": " + (Result ? "yes" : "no") + (Source.Length > 0 ? " (" + Source + ")" : string.Empty);
}
