// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;
using Xunit.Sdk;

namespace Denice.TestHelpers;

/// <summary>
/// The test catalog of a test assembly (docs/feature-release-tracking-spec.html, "Which test checked which promise?", the
/// Catalog): each test method xUnit runs, with its class, whether it is a Fact or a Theory, the requirements it checks
/// (<see cref="ChecksAttribute"/>), its name before a rename (<see cref="RenamedFromAttribute"/>), where a Theory's cases
/// come from, its Unstable causes (<see cref="UnstableAttribute"/>) and its xUnit traits, as one JSON document. Every test project's entry
/// point writes it when it is started with the one argument <see cref="Argument"/> (<see cref="UnstableTests.Listed"/>);
/// eng/test-results.py joins it to the test run's results by method, and evaluates each test run's filter against it.
/// </summary>
public static class TestCatalog
{
    /// <summary>The test executable's argument that writes the catalog.</summary>
    public const string Argument = "test-catalog";

    /// <summary>The version of the catalog's format, written into it as <c>schema</c>.</summary>
    public const int SchemaVersion = 1;

    // The test methods xUnit 2 discovers: every method of a public class that is not abstract (a static class counts) carrying
    // FactAttribute, which TheoryAttribute derives from, inherited instance methods included, as xUnit lists them.
    private const BindingFlags TestMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower,
        WriteIndented = true,
    };

    /// <summary>Gets the catalog of a test assembly: every test method of its public test classes.</summary>
    /// <param name="assembly">The test assembly.</param>
    /// <returns>The catalog, as JSON.</returns>
    public static string Json(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return Json(assembly.GetName().Name ?? string.Empty, assembly.GetExportedTypes().Where(type => type.IsClass && (!type.IsAbstract || type.IsSealed)));
    }

    /// <summary>Gets the catalog of test classes.</summary>
    /// <param name="assembly">The name of the test assembly the classes are in.</param>
    /// <param name="classes">The test classes.</param>
    /// <returns>The catalog, as JSON.</returns>
    /// <remarks>
    /// The format, schema 1, keys in this order:
    /// <list type="bullet">
    /// <item><c>assembly</c>: the test assembly's name; <c>schema</c>: 1; <c>tests</c>: one entry per test method, sorted
    /// by <c>method</c>, each with the keys below.</item>
    /// <item><c>case-sources</c>: where a Theory's cases come from, sorted by <c>source</c> then <c>from</c>; empty for a
    /// Fact. <c>{"rows": n, "source": "InlineData"}</c> counts the method's InlineData rows, whose values are test inputs
    /// and are never written; <c>{"from": "type.Member", "source": "MemberData"}</c>;
    /// <c>{"from": "Namespace.Class", "source": "ClassData"}</c>; <c>{"source": "Name"}</c> for any other data attribute,
    /// by its name without <c>Attribute</c>.</item>
    /// <item><c>class</c>: the full name of the class xUnit runs the method in; <c>kind</c>: <c>fact</c> or
    /// <c>theory</c>.</item>
    /// <item><c>method</c>: the class's full name, a dot and the method's name, the name a TRX report gives the method's
    /// results.</item>
    /// <item><c>monikers</c>: its Checks monikers, sorted, each once; <c>renamed-from</c>: its RenamedFrom name, or
    /// <c>null</c>.</item>
    /// <item><c>traits</c>: its xUnit traits (<see cref="TraitReader"/>), from the assembly, the method and the class, by
    /// name, each with its values sorted: <c>{"Category": ["GpuHardware"]}</c>; empty when it has none.</item>
    /// <item><c>unstable</c>: its Unstable causes, sorted by <c>cause</c>, each <c>{"cause", "issue", "signature"}</c>.</item>
    /// </list>
    /// </remarks>
    public static string Json(string assembly, IEnumerable<Type> classes)
    {
        ArgumentNullException.ThrowIfNull(classes);

        List<Entry> tests = [.. classes
            .SelectMany(type => type.GetMethods(TestMethods)
                .Where(method => method.IsDefined(typeof(FactAttribute), inherit: true))
                .Select(method => Describe(type, method)))
            .OrderBy(entry => entry.Method, StringComparer.Ordinal)];
        return JsonSerializer.Serialize(new Document(assembly, SchemaVersion, tests), Format);
    }

    private static Entry Describe(Type type, MethodInfo method)
    {
        string name = type.FullName ?? type.Name;
        return new(
            SourcesOf(type, method),
            name,
            method.GetCustomAttribute<FactAttribute>(inherit: true) is TheoryAttribute ? "theory" : "fact",
            name + "." + method.Name,
            [.. method.GetCustomAttributes<ChecksAttribute>().Select(checks => checks.Moniker).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            method.GetCustomAttribute<RenamedFromAttribute>()?.PreviousName,
            TraitReader.Of(type, method),
            [.. method.GetCustomAttributes<UnstableAttribute>().Select(flag => new UnstableCause(flag.Cause, flag.Issue, flag.Signature)).OrderBy(cause => cause.Cause, StringComparer.Ordinal)]);
    }

    private static List<CaseSource> SourcesOf(Type type, MethodInfo method)
    {
        DataAttribute[] data = [.. method.GetCustomAttributes<DataAttribute>(inherit: true)];
        int rows = data.Count(source => source is InlineDataAttribute);
        IEnumerable<CaseSource> inline = rows > 0 ? [new CaseSource(null, rows, SourceName(typeof(InlineDataAttribute)))] : [];
        return [.. inline
            .Concat(data.Where(source => source is not InlineDataAttribute).Select(source => new CaseSource(Origin(type, source), null, SourceName(source.GetType()))))
            .OrderBy(source => source.Source, StringComparer.Ordinal)
            .ThenBy(source => source.From, StringComparer.Ordinal)];
    }

    // Where a data attribute's cases come from: a member's type and name, or a class; nothing for another attribute.
    private static string? Origin(Type type, DataAttribute source) => source switch
    {
        MemberDataAttributeBase member => (member.MemberType ?? type).FullName + "." + member.MemberName,
        ClassDataAttribute rows => rows.Class.FullName,
        _ => null,
    };

    private static string SourceName(Type attribute)
    {
        const string Suffix = nameof(Attribute);
        return attribute.Name.EndsWith(Suffix, StringComparison.Ordinal) ? attribute.Name[..^Suffix.Length] : attribute.Name;
    }

    private sealed record Document(string Assembly, int Schema, IReadOnlyList<Entry> Tests);

    private sealed record Entry(
        IReadOnlyList<CaseSource> CaseSources,
        string Class,
        string Kind,
        string Method,
        IReadOnlyList<string> Monikers,
        string? RenamedFrom,
        IReadOnlyDictionary<string, string[]> Traits,
        IReadOnlyList<UnstableCause> Unstable);

    private sealed record CaseSource(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? From,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Rows,
        string Source);

    private sealed record UnstableCause(string Cause, string Issue, string Signature);
}
