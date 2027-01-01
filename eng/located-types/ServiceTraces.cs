// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;

namespace Denice.LocatedTypes;

/// <summary>
/// What the services scan (<see cref="ServiceScan"/>) read from production assemblies, before it is judged: every class
/// and struct, its fields, its uses of the lookup, of I/O and of native code, every <c>new</c> of a Denice type outside a
/// <c>Register</c> method, every <c>ServiceLookup.Get</c> and every registration. Each record holds plain text, so it is
/// written to and read back from a project's facts file (<see cref="FactFile"/>), and the records read on one OS and on
/// another are merged by value (<see cref="Add"/>): an assembly compiled for several OSes is counted once, and a file or
/// line that exists on one OS only is counted once.
/// </summary>
internal sealed class ServiceTraces
{
    /// <summary>Gets the classes and structs declared in source.</summary>
    internal HashSet<TypeTrace> Types { get; } = [];

    /// <summary>Gets the fields of those classes and structs, constants left out.</summary>
    internal HashSet<FieldTrace> Fields { get; } = [];

    /// <summary>Gets the calls on I/O or native code, each charged to the nearest enclosing type declaration.</summary>
    internal HashSet<UseTrace> Uses { get; } = [];

    /// <summary>Gets every <c>ServiceLookup.Get&lt;T&gt;()</c> and <c>ServiceLookup.All&lt;T&gt;()</c> call.</summary>
    internal HashSet<LookupTrace> Lookups { get; } = [];

    /// <summary>Gets every <c>new</c> of a Denice class or struct written outside a <c>Register</c> method.</summary>
    internal HashSet<NewTrace> News { get; } = [];

    /// <summary>Gets every registration, once for each class it reaches.</summary>
    internal HashSet<RegistrationTrace> Registrations { get; } = [];

    /// <summary>Gets the package types production fields hold, as the one definition of native reads them.</summary>
    internal HashSet<LibraryTrace> Libraries { get; } = [];

    /// <summary>Gets the production assemblies the traces were read from.</summary>
    internal HashSet<string> Scanned { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds everything <paramref name="other"/> holds.
    /// </summary>
    /// <param name="other">The traces read on another OS.</param>
    internal void Add(ServiceTraces other)
    {
        Types.UnionWith(other.Types);
        Fields.UnionWith(other.Fields);
        Uses.UnionWith(other.Uses);
        Lookups.UnionWith(other.Lookups);
        News.UnionWith(other.News);
        Registrations.UnionWith(other.Registrations);
        Libraries.UnionWith(other.Libraries);
        Scanned.UnionWith(other.Scanned);
    }
}
