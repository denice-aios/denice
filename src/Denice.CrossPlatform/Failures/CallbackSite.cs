// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Failures;

/// <summary>
/// A native callback site and the exception types its callee documents. A recorded failure of one of those types is
/// expected; any other type is recorded as an unexpected failure.
/// </summary>
internal sealed class CallbackSite
{
    private readonly Type[] _expected;

    private CallbackSite(string name, Type[] expected)
    {
        Name = name;
        _expected = expected;
    }

    /// <summary>Gets the site's name.</summary>
    internal string Name { get; }

    /// <inheritdoc />
    public override string ToString() => Name;

    /// <summary>Creates a site.</summary>
    /// <param name="name">The site's name.</param>
    /// <param name="expected">The exception types the site's callee documents; none when its errors are data.</param>
    /// <returns>The site.</returns>
    internal static CallbackSite Create(string name, params Type[] expected)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(expected);
        return new CallbackSite(name, [.. expected]);
    }

    /// <summary>Gets a value indicating whether a failure is of one of the site's documented types.</summary>
    /// <param name="failure">The failure.</param>
    /// <returns>Whether the failure is expected at this site.</returns>
    internal bool Expects(Exception failure) => Array.Exists(_expected, type => type.IsInstanceOfType(failure));
}
