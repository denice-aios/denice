// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Denice.Analyzers;

namespace Denice.LocatedTypes;

/// <summary>
/// Judges what the services scan read (<see cref="ServiceTraces"/>, merged over every OS) and adds the services facts to
/// the entry of each class involved in service work (<see cref="AddFacts"/>). A class's mark is, first
/// match wins: <see cref="RegisteredByClass"/> or <see cref="RegisteredByContract"/> when a registration makes it with
/// <c>new</c> (by class when the class itself is the <c>T</c> of one of its registrations); <see cref="MadeByMaker"/> when a
/// registration's maker lambda or choice makes it; <see cref="UnregisteredServiceWork"/> for any other class or struct
/// (records left out, the lookup's own assembly left out) that calls <c>ServiceLookup.Get</c> or <c>All</c>, does service
/// work (<see cref="UseKinds.Work"/>), or holds a native or I/O handle in an instance field. A call written inside a
/// <c>Register</c> method counts for nothing but a <c>Get</c> by class.
/// </summary>
internal sealed class ServiceTable
{
    /// <summary>The mark of a class a registration makes with <c>new</c> under contracts only.</summary>
    internal const string RegisteredByContract = "registered-by-contract";

    /// <summary>The mark of a class a registration makes with <c>new</c> that is itself a registration's <c>T</c>.</summary>
    internal const string RegisteredByClass = "registered-by-class";

    /// <summary>The mark of a class a registration's maker lambda or choice makes (not located).</summary>
    internal const string MadeByMaker = "made-by-maker";

    /// <summary>The mark of an unregistered class or struct that does service work.</summary>
    internal const string UnregisteredServiceWork = "unregistered-service-work";

    private const string New = "new";

    private const string Alias = "alias";

    private static readonly ImmutableHashSet<string> UnregisteredKinds = ["class", "sealed", "abstract", "static", "struct"];

    private readonly IReadOnlySet<string> located;
    private readonly Dictionary<string, TypeTrace> types;
    private readonly ILookup<string, FieldTrace> fields;
    private readonly ILookup<string, RegistrationTrace> registrations;
    private readonly ILookup<string, UseTrace> uses;
    private readonly ILookup<string, LookupTrace> lookups;
    private readonly ILookup<string, LookupTrace> getsByClass;
    private readonly ILookup<string, NewTrace> news;
    private readonly Dictionary<string, string> marks;

    /// <summary>
    /// Initializes a new instance of the <see cref="ServiceTable"/> class: judges every class and struct of the traces.
    /// </summary>
    /// <param name="traces">What the scan read, over every OS.</param>
    /// <param name="located">The metadata name of every type any production project locates.</param>
    internal ServiceTable(ServiceTraces traces, IReadOnlySet<string> located)
    {
        this.located = located;
        types = traces.Types
            .Where(type => traces.Scanned.Contains(type.Assembly) && !string.Equals(type.Assembly, ServiceType.LookupAssemblyName, StringComparison.Ordinal))
            .GroupBy(type => type.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(type => type.Site, StringComparer.Ordinal).First(), StringComparer.Ordinal);
        fields = traces.Fields.ToLookup(field => field.Owner, StringComparer.Ordinal);
        registrations = traces.Registrations.ToLookup(registration => registration.Class, StringComparer.Ordinal);
        uses = traces.Uses.Where(use => !use.InRegister).ToLookup(use => use.Owner, StringComparer.Ordinal);
        lookups = traces.Lookups.Where(lookup => !lookup.InRegister).ToLookup(lookup => lookup.Owner, StringComparer.Ordinal);
        getsByClass = traces.Lookups.Where(lookup => !lookup.IsAll).ToLookup(lookup => lookup.Requested, StringComparer.Ordinal);
        news = traces.News.ToLookup(made => made.Made, StringComparer.Ordinal);
        marks = types.Values
            .Select(type => (type.Name, Mark: MarkOf(type)))
            .Where(entry => entry.Mark is not null)
            .ToDictionary(entry => entry.Name, entry => entry.Mark!, StringComparer.Ordinal);
    }

    /// <summary>
    /// Adds a type's services facts to its entry when it is involved in service work: its mark, how it is made and reached,
    /// its fields, what it holds, its static mutable state, its lookups, its <c>new</c> sites and its I/O.
    /// </summary>
    /// <param name="entry">The type's entry.</param>
    /// <param name="name">The type's metadata name.</param>
    internal void AddFacts(FlowMapping entry, string name)
    {
        if (!marks.TryGetValue(name, out string? mark))
        {
            return;
        }

        TypeTrace type = types[name];
        RegistrationTrace[] reaching = registrations[name].ToArray();
        FieldTrace[] own = InstanceFields(name).ToArray();
        int inherited = InheritedFields(type);
        entry.Add("mark", mark)
            .AddList("made", reaching.Where(registration => !string.Equals(registration.Shape, Alias, StringComparison.Ordinal)).Select(registration => $"{registration.Form} {registration.Shape} {registration.Site}"))
            .AddList("under", reaching.Select(registration => registration.Located))
            .AddCount("getsByClass", getsByClass[name].Count())
            .AddCounts("fields", FieldKinds.Order, own.Select(KindOf))
            .AddList("holds", own.SelectMany(field => field.Denice.Split(';').Where(DoesUnlocatedWork).Take(1).Select(held => $"{field.Name} {held}")))
            .Add("base", inherited > 0 ? type.Base : null)
            .AddCount("baseFields", inherited)
            .AddList("staticMutable", fields[name].Where(field => field.IsStaticMutable).Select(field => field.Name))
            .AddCount("lookups", lookups[name].Count())
            .AddList("newAt", news[name].Select(made => made.Site))
            .AddCounts("io", UseKinds.Order, uses[name].Select(use => use.Kind));
    }

    /// <summary>
    /// Gets what a field holds (<see cref="FieldKinds"/>): a located type in its tree makes it a service; a struct of another
    /// project's <c>*.Native</c> assembly makes it native unless that project declares the struct as a record.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns>One of the kinds of <see cref="FieldKinds.Order"/>.</returns>
    internal string KindOf(FieldTrace field)
    {
        if (field.Parts.Split(';').Any(located.Contains))
        {
            return FieldKinds.Service;
        }

        bool native = field.NativeUnlessRecord.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Any(name => !(types.TryGetValue(name, out TypeTrace? declared) && declared.Kind is "record" or "record-struct"));
        return native ? FieldKinds.Worst([field.Category, FieldKinds.Native]) : field.Category;
    }

    private string? MarkOf(TypeTrace type)
    {
        RegistrationTrace[] reaching = registrations[type.Name].ToArray();
        if (reaching.Any(registration => string.Equals(registration.Shape, New, StringComparison.Ordinal)))
        {
            return reaching.Any(registration => string.Equals(registration.Located, type.Name, StringComparison.Ordinal)) ? RegisteredByClass : RegisteredByContract;
        }

        if (reaching.Any(registration => registration.Shape is "maker" or "choice"))
        {
            return MadeByMaker;
        }

        bool works = lookups[type.Name].Any()
            || uses[type.Name].Any(use => UseKinds.Work.Contains(use.Kind))
            || InstanceFields(type.Name).Any(field => KindOf(field) is FieldKinds.Native or FieldKinds.Io);
        return works && UnregisteredKinds.Contains(type.Kind) ? UnregisteredServiceWork : null;
    }

    private IEnumerable<FieldTrace> InstanceFields(string owner) => fields[owner].Where(field => !field.IsStatic);

    private bool IsRegistered(string name) => marks.TryGetValue(name, out string? mark) && mark is RegisteredByClass or RegisteredByContract;

    private bool DoesUnlocatedWork(string name) => marks.TryGetValue(name, out string? mark) && mark is MadeByMaker or UnregisteredServiceWork;

    // The instance fields of the unregistered Denice classes the type derives from.
    private int InheritedFields(TypeTrace type)
    {
        int count = 0;
        for (string? parent = type.Base; parent is not null && types.TryGetValue(parent, out TypeTrace? next) && !IsRegistered(parent); parent = next.Base)
        {
            count += InstanceFields(parent).Count();
        }

        return count;
    }
}
