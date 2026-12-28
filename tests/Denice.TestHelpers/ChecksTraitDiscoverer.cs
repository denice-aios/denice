// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Denice.TestHelpers;

/// <summary>
/// Gives xUnit the trait of a <see cref="ChecksAttribute"/>: <c>Checks</c> with the requirement's moniker, so a test filter
/// (<c>Checks=tabs-r3</c>) can select the tests of one requirement.
/// </summary>
public sealed class ChecksTraitDiscoverer : ITraitDiscoverer
{
    /// <summary>The trait naming one requirement a test checks.</summary>
    public const string Trait = "Checks";

    /// <inheritdoc/>
    public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
    {
        ArgumentNullException.ThrowIfNull(traitAttribute);

        // The attribute's one constructor argument: the moniker.
        return [new(Trait, (string)traitAttribute.GetConstructorArguments().Single())];
    }
}
