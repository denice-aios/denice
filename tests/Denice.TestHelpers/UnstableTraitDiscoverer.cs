// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Denice.TestHelpers;

/// <summary>
/// Gives xUnit the traits of an <see cref="UnstableAttribute"/>: <c>Stability=Unstable</c>, and <c>UnstableCause</c> with
/// the cause and its issue, so a test filter can select the flagged tests.
/// </summary>
public sealed class UnstableTraitDiscoverer : ITraitDiscoverer
{
    /// <summary>The trait whose value says a test is unstable.</summary>
    public const string Trait = "Stability";

    /// <summary>The <see cref="Trait"/> value of a flagged test.</summary>
    public const string Unstable = "Unstable";

    /// <summary>The trait naming one cause of a flagged test, with the issue that tracks it.</summary>
    public const string CauseTrait = "UnstableCause";

    /// <inheritdoc/>
    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
    {
        ArgumentNullException.ThrowIfNull(traitAttribute);

        // The attribute's constructor arguments, in order: cause, issue, signature.
        object[] arguments = [.. traitAttribute.GetConstructorArguments()];
        return [new(Trait, Unstable), new(CauseTrait, arguments[0] + " " + arguments[1])];
    }
}
