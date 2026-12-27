// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Denice.Analyzers;

namespace Denice.LocatedTypes;

/// <summary>
/// The one types file: an entry for every type declared in production code, with its category and its facts, and the
/// report on the categories. A type's category comes from the built rules first (<see cref="CategoryRules"/>: Enum, then
/// Resource), otherwise from the temporary decisions file (<see cref="TypeDecisions"/>). The report counts the decisions
/// (outstanding work), the types with no category, the decisions a rule now makes the same way, the decisions whose type no
/// longer exists (with the types that most likely replaced it), and every type where a rule and a decision disagree.
/// </summary>
internal sealed class TypeTable
{
    private const string ByRule = "rule";

    private const string ByDecision = "decision";

    // Every type, by assembly and metadata name (each per-OS assembly has its own Denice.CrossPlatform.PlatformServices).
    private readonly Dictionary<(string Assembly, string Name), TypeTrace> types;
    private readonly ILookup<string, FieldTrace> fields;
    private readonly Dictionary<string, TypeDecision> decisions;
    private readonly ServiceTable services;
    private readonly Dictionary<string, (string Category, string Why)> ruled = new(StringComparer.Ordinal);

    private TypeTable(ServiceTraces traces, IReadOnlyList<TypeDecision> decisions, IReadOnlySet<string> located)
    {
        types = traces.Types
            .Where(type => traces.Scanned.Contains(type.Assembly))
            .GroupBy(type => (type.Assembly, type.Name))
            .ToDictionary(group => group.Key, group => group.OrderBy(type => type.Site, StringComparer.Ordinal).First());
        fields = traces.Fields.ToLookup(field => field.Owner, StringComparer.Ordinal);
        this.decisions = decisions.ToDictionary(decision => decision.Type, StringComparer.Ordinal);
        services = new ServiceTable(traces, located);
        ApplyRules();
    }

    /// <summary>
    /// Gets the types file's text: the completeness flag, the assemblies with their out-of-date marks, one line per type,
    /// and the report.
    /// </summary>
    /// <param name="traces">What the scan read, over every OS.</param>
    /// <param name="decisions">The temporary decisions.</param>
    /// <param name="assemblies">The production assemblies.</param>
    /// <param name="outOfDate">Each out-of-date assembly's marks: the OS and why.</param>
    /// <param name="renames">The source files renamed since a commit (<see cref="TypeDecisions.Renames"/>).</param>
    /// <returns>The text.</returns>
    internal static string Text(
        ServiceTraces traces,
        IReadOnlyList<TypeDecision> decisions,
        IReadOnlySet<string> assemblies,
        IReadOnlyDictionary<string, List<string>> outOfDate,
        Func<string, IReadOnlyList<(string From, string To)>?> renames)
    {
        var located = new HashSet<string>(
            traces.Registrations.SelectMany(registration => string.Equals(registration.Shape, "new", StringComparison.Ordinal) ? [registration.Located, registration.Class] : new[] { registration.Located }),
            StringComparer.Ordinal);
        var table = new TypeTable(traces, decisions, located);
        var yaml = new StringBuilder(outOfDate.Count == 0 ? "complete: true\n" : "complete: false\n").Append("assemblies:\n");
        foreach (string assembly in assemblies.Order(StringComparer.Ordinal))
        {
            yaml.Append("  - name: ").Append(assembly).Append('\n');
            if (!traces.Scanned.Contains(assembly))
            {
                yaml.Append("    facts: none\n");
            }

            if (outOfDate.TryGetValue(assembly, out List<string>? marks))
            {
                yaml.Append("    outOfDate: [").Append(string.Join(", ", marks)).Append("]\n");
            }
        }

        yaml.Append("types:\n");
        foreach (TypeTrace type in table.types.Values.OrderBy(type => type.Name, StringComparer.Ordinal).ThenBy(type => type.Assembly, StringComparer.Ordinal))
        {
            yaml.Append("  - ").Append(table.EntryOf(type)).Append('\n');
        }

        yaml.Append(traces.Libraries.Count == 0 ? "libraryTypes: []\n" : "libraryTypes:\n");
        foreach (LibraryTrace library in traces.Libraries.DistinctBy(library => library.Type, StringComparer.Ordinal).OrderBy(library => library.Type, StringComparer.Ordinal))
        {
            FieldTrace[] holding = traces.Fields.Where(field => Split(field.Parts).Contains(library.Type, StringComparer.Ordinal)).OrderBy(field => field.Site, StringComparer.Ordinal).ToArray();
            yaml.Append("  - ").Append(new FlowMapping()
                .Add("type", library.Type).Add("package", library.Package).Add("kind", library.Kind)
                .Add("disposability", library.Disposability).Add("boundary", library.Boundary)
                .AddCount("fields", holding.Length).Add("at", holding.FirstOrDefault()?.Site)
                .AddText("read", library.Read.Length == 0 ? null : library.Read)).Append('\n');
        }

        return yaml.Append(table.Report(renames)).ToString();
    }

    // A struct is a copy, never a Resource (the owner, 2026-12-19: a layout "should never imply native").
    private static bool IsStruct(TypeTrace type) => type.Kind is "struct" or "record-struct";

    private static string[] Split(string joined) => joined.Split(';', StringSplitOptions.RemoveEmptyEntries);

    // The built rules, in their order: Enum, then Resource, whose rule (2) is applied until no further type is found to
    // hold another Resource.
    private void ApplyRules()
    {
        foreach (TypeTrace type in types.Values)
        {
            if (CategoryRules.IsEnum(type.Kind))
            {
                ruled[type.Name] = (CategoryRules.Enum, "declared with enum");
            }
            else if (type.HandleBase is { } handleBase)
            {
                ruled[type.Name] = (CategoryRules.Resource, $"rule 1: derives from {handleBase}");
            }
            else if (!IsStruct(type) && fields[type.Name].FirstOrDefault(field => field.Releasable.Length > 0) is { } holder)
            {
                ruled[type.Name] = (CategoryRules.Resource, $"rule 2: {holder.Name} holds {Split(holder.Releasable)[0]}");
            }
        }

        for (bool found = true; found;)
        {
            found = false;
            foreach (string name in types.Values.Where(type => !IsStruct(type)).Select(type => type.Name).Where(name => !ruled.ContainsKey(name)).Distinct(StringComparer.Ordinal).ToArray())
            {
                if (fields[name].Select(field => (Field: field.Name, Held: Split(field.DeniceTypes).FirstOrDefault(IsResource))).FirstOrDefault(pair => pair.Held is not null) is { Held: { } held } holder)
                {
                    ruled[name] = (CategoryRules.Resource, $"rule 2: {holder.Field} holds another Resource, {held}");
                    found = true;
                }
            }
        }
    }

    private bool IsResource(string name) => ruled.TryGetValue(name, out var rule) && string.Equals(rule.Category, CategoryRules.Resource, StringComparison.Ordinal);

    private FlowMapping EntryOf(TypeTrace type)
    {
        bool byRule = ruled.TryGetValue(type.Name, out var rule);
        TypeDecision? decision = decisions.GetValueOrDefault(type.Name);
        bool isResource = IsResource(type.Name);
        string? by = null;
        if (byRule)
        {
            by = ByRule;
        }
        else if (decision is not null)
        {
            by = ByDecision;
        }

        bool disposable = Split(type.Implements).Contains("System.IDisposable", StringComparer.Ordinal);
        var entry = new FlowMapping()
            .Add("type", type.Name)
            .Add("assembly", type.Assembly)
            .Add("namespace", type.Namespace)
            .Add("kind", type.Kind)
            .Add("at", type.Site)
            .Add("category", byRule ? rule.Category : decision?.Category)
            .Add("by", by)
            .Add("decision", byRule ? decision?.Category : null)
            .AddText("why", byRule ? rule.Why : decision?.Reason)
            .AddText("debt", isResource && !disposable ? "A Resource that is not IDisposable is also Debt." : decision?.Debt)
            .AddList("derives", Split(type.Derives))
            .AddList("implements", Split(type.Implements))
            .AddList("attributes", Split(type.Attributes))
            .AddList("native", fields[type.Name].Where(field => string.Equals(services.KindOf(field), FieldKinds.Native, StringComparison.Ordinal)).Select(field => $"{field.Name} {Split(field.Parts)[0]}"))
            .AddList("byAssignment", fields[type.Name].Where(field => field.Native.Contains(nameof(NativeAnswer.ByWhatIsAssigned), StringComparison.Ordinal)).Select(field => $"{field.Name} {Split(field.Parts)[0]}"));
        services.AddFacts(entry, type.Name);
        return entry;
    }

    private string Report(Func<string, IReadOnlyList<(string From, string To)>?> renames)
    {
        var cache = new Dictionary<string, IReadOnlyList<(string From, string To)>?>(StringComparer.Ordinal);
        IReadOnlyList<(string From, string To)>? Renamed(string commit)
        {
            if (!cache.TryGetValue(commit, out var known))
            {
                known = renames(commit);
                cache[commit] = known;
            }

            return known;
        }

        var names = types.Keys.Select(key => key.Name).ToHashSet(StringComparer.Ordinal);
        TypeDecision[] orphans = decisions.Values.Where(decision => !names.Contains(decision.Type)).OrderBy(decision => decision.Type, StringComparer.Ordinal).ToArray();
        var disagreements = decisions.Values
            .Where(decision => ruled.TryGetValue(decision.Type, out var rule) && !string.Equals(rule.Category, decision.Category, StringComparison.Ordinal))
            .OrderBy(decision => decision.Type, StringComparer.Ordinal)
            .ToArray();
        int agree = decisions.Values.Count(decision => ruled.TryGetValue(decision.Type, out var rule) && string.Equals(rule.Category, decision.Category, StringComparison.Ordinal));
        int uncategorized = types.Keys.Count(key => !ruled.ContainsKey(key.Name) && !decisions.ContainsKey(key.Name));

        var yaml = new StringBuilder("report:\n")
            .Append("  types: ").Append(types.Count).Append('\n')
            .Append("  byRule: ").Append(types.Keys.Count(key => ruled.ContainsKey(key.Name))).Append('\n')
            .Append("  byDecision: ").Append(types.Keys.Count(key => !ruled.ContainsKey(key.Name) && decisions.ContainsKey(key.Name))).Append('\n')
            .Append("  uncategorized: ").Append(uncategorized).Append('\n')
            .Append("  decisions: ").Append(decisions.Count).Append('\n')
            .Append("  decisionsARuleMakes: ").Append(agree).Append('\n');
        yaml.Append(orphans.Length == 0 ? "  orphans: []\n" : "  orphans:\n");
        IReadOnlyCollection<TypeTrace> all = types.Values;
        foreach (TypeDecision orphan in orphans)
        {
            (IReadOnlyList<string> likely, string? note) = TypeDecisions.Likely(orphan, all, Renamed);
            yaml.Append("    - ").Append(new FlowMapping()
                .Add("type", orphan.Type).Add("category", orphan.Category).Add("commit", orphan.Commit)
                .AddList("likely", likely).AddText("note", note)).Append('\n');
        }

        yaml.Append(disagreements.Length == 0 ? "  disagreements: []\n" : "  disagreements:\n");
        foreach (TypeDecision decision in disagreements)
        {
            yaml.Append("    - ").Append(new FlowMapping()
                .Add("type", decision.Type).Add("rule", ruled[decision.Type].Category).Add("decision", decision.Category)
                .AddText("ruleWhy", ruled[decision.Type].Why).AddText("decisionWhy", decision.Reason)).Append('\n');
        }

        return yaml.ToString();
    }
}
