// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The ownership analysis read over a whole compilation: what DN0110 (<see cref="DisposeOwnedFieldsAnalyzer"/>), the
/// native-value confinement rule (DN0113), the Resource rule (DN0114) and the borrow rule (DN0115) know about the values
/// each class keeps. Every body is read once by the ownership analysis' points-to phase (<see cref="OwnershipBody"/>); the
/// facts keep, for every place a class keeps a value past a method (<see cref="StoredSlot"/>), each value written to it
/// (also by another class's code, an object initializer, a collection put into the field, a positional record property or
/// a captured primary-constructor parameter), and the calls that release what it holds (a call named close, free,
/// release, destroy... given the slot's value or made on it). At the compilation's end each written value is read for
/// where it came from (<see cref="ValueOrigin"/>), following it through calls into the bodies that return it, into the
/// implementations of an interface or virtual method, and, when asked, from a parameter back to the callers that pass it.
/// For each type the facts also hold DN0110's own decision (<see cref="TypeFieldOwnership"/>): which disposable fields it
/// owns, and which fields (disposable or native) its Dispose methods dispose or release.
/// </summary>
internal sealed partial class OwnershipFacts
{
    private static readonly string[] BoxedHandle = { "the handle it boxes (a SafeHandle or CriticalHandle)" };

    private readonly Compilation _compilation;
    private readonly DisposalTypes _types;
    private readonly NativeThings _natives;
    private readonly ConcurrentDictionary<IMethodSymbol, OwnershipBody> _bodies = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<StoredSlot, ConcurrentQueue<FieldWrite>> _writes = new();
    private readonly ConcurrentQueue<KeyValuePair<OwnershipBody, IInvocationOperation>> _released = new();
    private readonly ConcurrentDictionary<IParameterSymbol, ConcurrentQueue<KeyValuePair<OwnershipBody, IOperation>>> _arguments = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<INamedTypeSymbol, bool> _declared = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<INamedTypeSymbol, TypeFieldOwnership> _ownership = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<INamedTypeSymbol, bool> _holders = new(SymbolEqualityComparer.Default);
    private readonly System.Lazy<Dictionary<StoredSlot, List<string>>> _releases;
    private readonly System.Lazy<Dictionary<StoredSlot, FieldWrite[]>> _resolved;
    private HashSet<ITypeSymbol>? _shared;

    private OwnershipFacts(Compilation compilation, DisposalTypes types)
    {
        _compilation = compilation;
        _types = types;
        _natives = types.Natives;
        _releases = new System.Lazy<Dictionary<StoredSlot, List<string>>>(ResolveReleases);
        _resolved = new System.Lazy<Dictionary<StoredSlot, FieldWrite[]>>(Resolve);
    }

    // The classes this compilation's registration files register with Registrar.Shared: each is made once per layer.
    private HashSet<ITypeSymbol> SharedServices => _shared ??= new HashSet<ITypeSymbol>(
        _compilation.SyntaxTrees
            .Where(tree => LocatedRegistrations.IsRegistrationFile(tree.FilePath))
            .SelectMany(tree => LocatedRegistrations.In(tree, _compilation.GetSemanticModel(tree), CancellationToken.None))
            .Where(registration => registration.IsShared && registration.Implementation is not null)
            .Select(registration => registration.Implementation!.OriginalDefinition),
        SymbolEqualityComparer.Default);

    /// <summary>Starts gathering the facts of a compilation and registers what they read.</summary>
    /// <param name="context">The compilation start context.</param>
    /// <param name="onTypeEnd">What to do at each type's end with DN0110's finished view of it, if anything.</param>
    /// <param name="owners">The native owner table, or null for the production one.</param>
    /// <returns>The facts, or null when the compilation has no <see cref="IDisposable"/> (DN0110 then does not run).</returns>
    public static OwnershipFacts? Start(CompilationStartAnalysisContext context, System.Action<SymbolAnalysisContext, TypeFieldOwnership>? onTypeEnd = null, NativeOwnerTable? owners = null)
    {
        if (DisposalTypes.Of(context.Compilation, owners ?? NativeOwners.Table) is not { } types)
        {
            return null;
        }

        var facts = new OwnershipFacts(context.Compilation, types);
        context.RegisterSymbolStartAction(start => facts.OnType(start, onTypeEnd), SymbolKind.NamedType);
        context.RegisterOperationBlockAction(facts.OnBody);
        return facts;
    }

    /// <summary>Returns how the reports name a slot: its name and type.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The name.</returns>
    public static string Describe(StoredSlot slot) =>
        "'" + slot.Name + "' of type '" + slot.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + "'";

    /// <summary>Returns DN0110's finished view of a type, once the type's analysis has ended.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The view, or null when the type has no field to own or release.</returns>
    public TypeFieldOwnership? OwnershipOf(INamedTypeSymbol type) => _ownership.TryGetValue(type.OriginalDefinition, out TypeFieldOwnership? ownership) ? ownership : null;

    /// <summary>Returns whether a type is disposable.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsDisposable(ITypeSymbol type) => _types.IsDisposable(type);

    /// <summary>Returns whether a type is a native value released by a close, free or release call, not by Dispose.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsReleasedNative(ITypeSymbol type) => _types.IsReleasedNative(type);

    /// <summary>
    /// Returns whether a field keeps a library for the whole process, so it needs no release: a field of a native owner
    /// class (<see cref="DisposalTypes.KeepsForProcess"/>) where every value written is a library handle
    /// (<see cref="NativeThings.IsLibraryLoad(IMethodSymbol)"/>), an export looked up in a library
    /// (<see cref="NativeThings.IsLibraryExport"/>) or a constant. A library handle is kept in a static field, or in an
    /// instance field only of the process's one owner service (a class its own assembly registers with
    /// <c>Registrar.Shared</c>), because each load adds a reference; an export owns nothing and any field may keep it. A value the facts cannot trace to its maker (a copy of
    /// another field of the class) is none of these. DN0110 and DN0113 read it here alone. Call at the compilation's end.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool IsKeptForProcess(IFieldSymbol field)
    {
        if (!_types.KeepsForProcess(field) || StoredSlot.Of(field) is not { } slot || WritesOf(slot) is not { Count: > 0 } writes
            || !writes.All(write => IsConstant(write) || (write.Origins.Count > 0 && write.Origins.All(IsLibraryValue))))
        {
            return false;
        }

        // A load adds a reference each time it runs: an instance field keeps one only in the process's one owner service.
        // An export owns nothing, so any field may keep it.
        bool loads = writes.SelectMany(write => write.Origins).Any(origin => origin.Kind == ValueOriginKind.Created);
        return !loads || field.IsStatic || SharedServices.Contains(field.ContainingType.OriginalDefinition);
    }

    /// <summary>Returns every value written to a slot, each read for where it came from. Call at the compilation's end.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The writes.</returns>
    public IReadOnlyList<FieldWrite> WritesOf(StoredSlot slot) =>
        _resolved.Value.TryGetValue(slot, out FieldWrite[]? writes) ? writes : System.Array.Empty<FieldWrite>();

    /// <summary>
    /// Returns, for every class of this compilation, the native things (<see cref="NativeThings"/>) it owns in its instance
    /// slots, each named with why it is owned and the releases found for it. A disposable native thing in a disposable class
    /// is owned as DN0110 decides; any other is owned when the class made it (a creation, a call, an <c>out</c> argument; a
    /// raw native value only from a native creation) or got it through an <c>[Owned]</c> parameter. Call at the
    /// compilation's end.
    /// </summary>
    /// <returns>The owned slots, by class, each with why it is owned.</returns>
    public IReadOnlyDictionary<INamedTypeSymbol, List<KeyValuePair<StoredSlot, string>>> OwnedNativeSlots()
    {
        var owned = new Dictionary<INamedTypeSymbol, List<KeyValuePair<StoredSlot, string>>>(SymbolEqualityComparer.Default);
        foreach (INamedTypeSymbol holder in _holders.Keys)
        {
            owned[holder] = new List<KeyValuePair<StoredSlot, string>>();
        }

        foreach (KeyValuePair<StoredSlot, FieldWrite[]> slot in InstanceNativeSlots())
        {
            if (owned.TryGetValue(slot.Key.Holder, out List<KeyValuePair<StoredSlot, string>>? slots) && OwnedBy(slot.Key, slot.Value) is { } reason)
            {
                slots.Add(new KeyValuePair<StoredSlot, string>(slot.Key, reason));
            }
        }

        return owned;
    }

    /// <summary>Returns every class the Resource rule makes a Resource, with what it owns. Call at the compilation's end.</summary>
    /// <returns>The Resources.</returns>
    public IReadOnlyList<ResourceType> Resources() =>
        OwnedNativeSlots()
            .Select(holder => new KeyValuePair<INamedTypeSymbol, string[]>(
                holder.Key,
                (_natives.OwnsItsHandle(holder.Key) ? BoxedHandle : System.Array.Empty<string>())
                    .Concat(holder.Value.Select(slot => Describe(slot.Key) + " (" + slot.Value + "; " + ReleaseOf(slot.Key) + ")"))
                    .Distinct(System.StringComparer.Ordinal)
                    .OrderBy(reason => reason, System.StringComparer.Ordinal)
                    .ToArray()))
            .Where(holder => holder.Value.Length > 0)
            .Select(holder => new ResourceType(holder.Key, holder.Value, _types.IsDisposable(holder.Key)))
            .ToArray();

    /// <summary>
    /// Returns whether a type's Dispose methods release (or dispose) what a field holds on entry, as DN0110 decides it.
    /// Call at the compilation's end.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns><see langword="true"/> when they do.</returns>
    public bool IsReleasedInDispose(IFieldSymbol field) => OwnershipOf(field.ContainingType)?.IsDisposed(field.OriginalDefinition) == true;

    /// <summary>
    /// Returns every slot of a class that keeps a native thing it neither owns nor was handed, as far as the facts can
    /// tell: a raw native value from a call they cannot follow. Call at the compilation's end.
    /// </summary>
    /// <returns>The slots, each with why it cannot be decided.</returns>
    public IEnumerable<KeyValuePair<StoredSlot, string[]>> Undecided()
    {
        foreach (KeyValuePair<StoredSlot, FieldWrite[]> slot in InstanceNativeSlots())
        {
            string[] why = DetailsOf(slot.Value, ValueOriginKind.Undecidable, null);
            if (why.Length > 0 && OwnedBy(slot.Key, slot.Value) is null)
            {
                yield return new KeyValuePair<StoredSlot, string[]>(slot.Key, why);
            }
        }
    }

    /// <summary>
    /// Returns every slot of a class that keeps a native thing or a Resource it was handed, and is not marked
    /// <c>[Borrowed]</c>. Call at the compilation's end.
    /// </summary>
    /// <param name="resources">The compilation's Resources.</param>
    /// <returns>The slots, each with where its handed values came from.</returns>
    public IEnumerable<KeyValuePair<StoredSlot, string[]>> Borrowed(IReadOnlyList<ResourceType> resources)
    {
        var resourceSet = new HashSet<INamedTypeSymbol>(resources.Select(resource => resource.Type), SymbolEqualityComparer.Default);
        System.Func<INamedTypeSymbol, bool> resourceTypes = resourceSet.Contains;
        foreach (KeyValuePair<StoredSlot, FieldWrite[]> slot in _resolved.Value)
        {
            if (!_holders.ContainsKey(slot.Key.Holder) || _natives.OwnsItsHandle(slot.Key.Holder) || !_natives.Carries(slot.Key.Type, resourceTypes)
                || _types.MarkOf(slot.Key.Marked) == OwnershipMark.Borrowed || _types.MarkOf(slot.Key.Symbol) == OwnershipMark.Borrowed)
            {
                continue;
            }

            string[] handed = DetailsOf(slot.Value, ValueOriginKind.Handed, resourceTypes);
            if (handed.Length > 0)
            {
                yield return new KeyValuePair<StoredSlot, string[]>(slot.Key, handed);
            }
        }
    }

    /// <summary>
    /// Returns the native calls (<see cref="NativeThings.IsNativeCreation"/>) whose result some release call ends: a call
    /// named close, free, release, destroy... given a value (or a slot) that, followed through calls, handle boxes and
    /// parameters back to their callers, a native call made. Call at the compilation's end.
    /// </summary>
    /// <returns>The native calls a release is paired with.</returns>
    public ISet<IMethodSymbol> ReleasedMakers()
    {
        var makers = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (KeyValuePair<OwnershipBody, IInvocationOperation> release in _released)
        {
            foreach (PointsTo value in GivenTo(release.Value).Select(release.Key.ValueOf))
            {
                StoredSlot[] slots = SlotsReleasedBy(value).ToArray();
                IEnumerable<ValueOrigin> origins = slots.Length > 0
                    ? slots.SelectMany(WritesOf).SelectMany(write => write.Body is { } body ? OriginsOf(write.Value, body, body.Holder, followAll: true) : write.Origins)
                    : OriginsOf(value, release.Key, release.Key.Holder, followAll: true);
                makers.UnionWith(origins.Select(origin => origin.Maker).OfType<IMethodSymbol>());
            }
        }

        return makers;
    }

    /// <summary>Returns whether a value came from a library: a library handle (<c>NativeLibrary.Load</c> or <c>TryLoad</c>
    /// made it) or an export looked up in a library (<c>GetExport</c>, <c>TryGetExport</c>).</summary>
    /// <param name="origin">Where the value came from.</param>
    /// <returns><see langword="true"/> when it did.</returns>
    internal static bool IsLibraryValue(ValueOrigin origin) =>
        (origin.Kind == ValueOriginKind.Created && NativeThings.IsLibraryLoad(origin.Maker))
        || (origin.Kind == ValueOriginKind.Handed && NativeThings.IsLibraryExport(origin.Source));

    // The values a call is given: its arguments and the object it is made on.
    // A write of a constant only: zero, or a raw value made from a constant number (a sentinel such as new IntPtr(-1)).
    private static bool IsConstant(FieldWrite write) =>
        write.Body is not null && write.Value.Kind == PointsToKind.Known && !write.Value.Locations.IsEmpty
        && write.Value.Locations.All(location => location.IsNull || (location.Creation is { } made && NativeThings.IsConstantRaw(made)));

    private static IEnumerable<IOperation> GivenTo(IInvocationOperation call) =>
        call.Arguments.Select(argument => argument.Value).Append(call.Instance).OfType<IOperation>();

    private static bool IsInside(ISymbol? symbol, INamedTypeSymbol holder)
    {
        for (INamedTypeSymbol? type = symbol as INamedTypeSymbol ?? symbol?.ContainingType; type is not null; type = type.ContainingType)
        {
            if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, holder))
            {
                return true;
            }
        }

        return false;
    }

    private static StoredSlot? SlotOf(IOperation? target) => target switch
    {
        IConversionOperation conversion => SlotOf(conversion.Operand),
        IFieldReferenceOperation field => StoredSlot.Of(field.Field),
        IPropertyReferenceOperation { Arguments.IsEmpty: true } property => StoredSlot.Of(property.Property),
        IPropertyReferenceOperation indexer => SlotOf(indexer.Instance),
        IArrayElementReferenceOperation element => SlotOf(element.ArrayReference),
        _ => null,
    };

    private static bool IsDirect(IOperation target) => target is IConversionOperation conversion
        ? IsDirect(conversion.Operand)
        : target is IFieldReferenceOperation or IPropertyReferenceOperation { Arguments.IsEmpty: true };

    private static bool IsCapture(IParameterReferenceOperation reference, ISymbol member) =>
        StoredSlot.IsPrimaryConstructorParameter(reference.Parameter)
        && !reference.Parameter.ContainingType.IsRecord
        && member is IMethodSymbol method
        && !SymbolEqualityComparer.Default.Equals(method, reference.Parameter.ContainingSymbol);

    // The method an initializer runs in: the primary constructor, or the first instance constructor (the static
    // constructor for a static member).
    private static IMethodSymbol? InitializerOwner(ISymbol member)
    {
        if (member.ContainingType is not { } type)
        {
            return null;
        }

        if (member.IsStatic)
        {
            return type.StaticConstructors.FirstOrDefault();
        }

        return type.InstanceConstructors.FirstOrDefault(constructor => constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax))
            ?? type.InstanceConstructors.FirstOrDefault();
    }

    // A slot whose value a release call is given: a field or property the value was read from, whatever object it was
    // read on (a local holding it, handle.Value, Interlocked.Exchange's previous value all read it).
    // An element of an array or collection is released out of the slot that holds the array or collection.
    private static IEnumerable<StoredSlot> SlotsReleasedBy(PointsTo value) =>
        value.Locations
            .Select(location => location.MemberKey as FlowEntity)
            .OfType<FlowEntity>()
            .SelectMany(entity => entity.Symbol switch
            {
                IFieldSymbol field => new[] { StoredSlot.Of(field) },
                IPropertySymbol { IsIndexer: false } property => new[] { StoredSlot.Of(property) },
                null or IPropertySymbol => SlotsReleasedBy(entity.InstanceLocation),
                _ => Enumerable.Empty<StoredSlot?>(),
            })
            .OfType<StoredSlot>()
            .Distinct();

    private bool Counts(FieldWrite write, System.Func<INamedTypeSymbol, bool>? resourceTypes) =>
        write.ValueType is null || _natives.Carries(write.ValueType, resourceTypes);

    // Why the holder owns a native thing kept in a slot. For a disposable field of a disposable class it is DN0110's own
    // decision (CA2213's flow: an object the class created, or an [Owned] parameter's); DN0110 reads a class that is not
    // disposable only as CA1001 does (a `new` assigned to the field), so there, and for a native thing that is not
    // disposable, it is a value the class made (a creation, a call, an out argument) or got through an [Owned] parameter.
    private string? OwnedBy(StoredSlot slot, IEnumerable<FieldWrite> writes)
    {
        if (slot.Symbol is IFieldSymbol field && _types.IsDisposable(field.Type) && OwnershipOf(slot.Holder) is { IsDisposable: true } ownership)
        {
            FieldSource? source = ownership.Owned().FirstOrDefault(owned => SymbolEqualityComparer.Default.Equals(owned.Key, field)).Value;
            if (source?.OwnedParameter is { } parameter)
            {
                return "[Owned] parameter '" + parameter.Name + "'";
            }

            return source is null ? null : "created";
        }

        return writes.Where(write => Counts(write, null)).SelectMany(write => write.Origins).FirstOrDefault(origin => origin.IsOwned)?.Detail;
    }

    private string[] DetailsOf(IEnumerable<FieldWrite> writes, ValueOriginKind kind, System.Func<INamedTypeSymbol, bool>? resourceTypes) =>
        writes
            .Where(write => Counts(write, resourceTypes))
            .SelectMany(write => write.Origins)
            .Where(origin => origin.Kind == kind)
            .Select(origin => origin.Detail)
            .Distinct(System.StringComparer.Ordinal)
            .OrderBy(detail => detail, System.StringComparer.Ordinal)
            .ToArray();

    private IEnumerable<KeyValuePair<StoredSlot, FieldWrite[]>> InstanceNativeSlots() =>
        _resolved.Value.Where(slot => !slot.Key.IsStatic && _holders.ContainsKey(slot.Key.Holder) && _natives.Carries(slot.Key.Type));

    private string ReleaseOf(StoredSlot slot) =>
        _releases.Value.TryGetValue(slot, out List<string>? releases)
            ? "released by " + string.Join(", ", releases.Distinct(System.StringComparer.Ordinal).OrderBy(release => release, System.StringComparer.Ordinal))
            : "no release found";

    // Reads every write for its origins, once, at the compilation's end; a value another class wrote into the holder's
    // field was handed in, whatever that class made it from.
    private Dictionary<StoredSlot, FieldWrite[]> Resolve()
    {
        foreach (FieldWrite write in _writes.Values.SelectMany(writes => writes))
        {
            write.Origins = OriginsOf(write);
        }

        return _writes.ToDictionary(slot => slot.Key, slot => slot.Value.ToArray());
    }

    private IReadOnlyList<ValueOrigin> OriginsOf(FieldWrite write)
    {
        if (write.Writer is { } writer)
        {
            return new[] { ValueOrigin.Handed("a write in " + writer) };
        }

        return write.Origin is { } known ? new[] { known } : OriginsOf(write.Value, write.Body!, write.Body!.Holder, followAll: false);
    }

    // The calls that release each slot: a release given the slot's value or made on it. A release given several slots
    // (eglDestroyContext(display, context)) releases the one its name names, when it names one.
    private Dictionary<StoredSlot, List<string>> ResolveReleases()
    {
        var releases = new Dictionary<StoredSlot, List<string>>();
        foreach (KeyValuePair<OwnershipBody, IInvocationOperation> release in _released)
        {
            string name = release.Value.TargetMethod.Name;
            StoredSlot[] given = GivenTo(release.Value).SelectMany(value => SlotsReleasedBy(release.Key.ValueOf(value))).Distinct().ToArray();
            StoredSlot[] named = given.Where(slot => name.IndexOf(slot.Name.TrimStart('_'), System.StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            foreach (StoredSlot slot in given.Length > 1 && named.Length > 0 ? named : given)
            {
                if (!releases.TryGetValue(slot, out List<string>? found))
                {
                    found = new List<string>();
                    releases.Add(slot, found);
                }

                found.Add(name + " in " + release.Key.Member.Name);
            }
        }

        return releases;
    }

    private void OnType(SymbolStartAnalysisContext context, System.Action<SymbolAnalysisContext, TypeFieldOwnership>? onTypeEnd)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (WellKnownType.IsDeclaredInCompilation(type, _compilation))
        {
            _declared[type] = true;
        }

        if (TypeFieldOwnership.Begin(context, _types) is { } ownership)
        {
            _ownership[type] = ownership;
            if (onTypeEnd is not null)
            {
                context.RegisterSymbolEndAction(end => onTypeEnd(end, ownership));
            }
        }

        if (type.TypeKind != TypeKind.Class || !WellKnownType.IsDeclaredInCompilation(type, _compilation)
            || (_natives.IsHandleBox(type) && !_natives.OwnsItsHandle(type)))
        {
            return;
        }

        _holders[type] = true;
        if (type.IsRecord)
        {
            // A positional record property is set from its parameter by the compiler, with no operation to read.
            foreach (IPropertySymbol property in type.GetMembers().OfType<IPropertySymbol>())
            {
                if (StoredSlot.PositionalParameterOf(property) is { } parameter && StoredSlot.Of(property) is { } slot)
                {
                    Add(slot, new FieldWrite(ValueOrigin.From(parameter, _types.MarkOf(parameter)), parameter.Type));
                }
            }
        }
    }

    private void OnBody(OperationBlockAnalysisContext context)
    {
        IMethodSymbol? owner = context.OwningSymbol as IMethodSymbol ?? InitializerOwner(context.OwningSymbol);
        IOperation? root = context.OperationBlocks.FirstOrDefault(block => block is IMethodBodyOperation or IConstructorBodyOperation or IBlockOperation)
            ?? context.OperationBlocks.FirstOrDefault(block => block is IFieldInitializerOperation or IPropertyInitializerOperation);
        if (owner is null || root is null)
        {
            return;
        }

        var run = new OwnershipRun(_types, OwnershipOptions.BodyOnly, context.Compilation, context.CancellationToken);
        foreach (OwnershipBody body in OwnershipBody.Analyze(context.GetControlFlowGraph(root), owner, context.OwningSymbol, run))
        {
            // An initializer runs in a constructor but is not its body: only a method's own body says what it returns.
            if (SymbolEqualityComparer.Default.Equals(body.Owner, body.Member) || body.Owner.MethodKind == MethodKind.LocalFunction)
            {
                _bodies[body.Owner.OriginalDefinition] = body;
            }

            foreach (IOperation operation in body.Operations)
            {
                Read(body, operation);
            }
        }
    }

    // What one operation of a body tells the facts: a value written to a slot, a value a release is given, a value passed
    // to a parameter, a captured primary-constructor parameter.
    private void Read(OwnershipBody body, IOperation operation)
    {
        switch (operation)
        {
            case ISimpleAssignmentOperation { Target: IFlowCaptureReferenceOperation captured } assignment:
                // `field ??= value` assigns through a captured reference to the field.
                foreach (IOperation target in body.ValueOf(captured).Captures)
                {
                    Store(body, SlotOf(target), assignment.Value, IsDirect(target) ? null : assignment.Value.Type);
                }

                break;
            case ISimpleAssignmentOperation assignment:
                Store(body, SlotOf(assignment.Target), assignment.Value, IsDirect(assignment.Target) ? null : assignment.Value.Type);
                if (assignment.Target is IPropertyReferenceOperation { Arguments.IsEmpty: false } indexer)
                {
                    foreach (IOperation key in indexer.Arguments.Select(argument => argument.Value))
                    {
                        Store(body, SlotOf(assignment.Target), key, key.Type);
                    }
                }

                break;
            case IArgumentOperation { Parameter: { } parameter } argument:
                _arguments.GetOrAdd(parameter.OriginalDefinition, _ => new ConcurrentQueue<KeyValuePair<OwnershipBody, IOperation>>())
                    .Enqueue(new KeyValuePair<OwnershipBody, IOperation>(body, argument.Value));
                if (parameter.RefKind is RefKind.Out or RefKind.Ref && IsDirect(argument.Value) && SlotOf(argument.Value) is { } slot)
                {
                    // A ref argument (Interlocked.Exchange, Volatile.Write) stores the call's 'value' argument; an out
                    // argument, or a ref one with none, what the call fills: a value made at the argument.
                    if (parameter.RefKind == RefKind.Ref && argument.Parent is IInvocationOperation call
                        && call.Arguments.FirstOrDefault(other => string.Equals(other.Parameter?.Name, "value", System.StringComparison.Ordinal)) is { } value)
                    {
                        Store(body, slot, body.ValueOf(value.Value), null);
                    }
                    else
                    {
                        Store(body, slot, PointsTo.To(ObjectLocation.Created(argument, slot.Type, ImmutableStack<IOperation>.Empty), mayBeNull: true), null);
                    }
                }

                break;
            case IInvocationOperation invocation:
                if (OwnershipBody.IsPut(invocation.TargetMethod, _types) && SlotOf(invocation.Instance) is { } collection)
                {
                    foreach (IOperation item in invocation.Arguments.Select(item => item.Value).Where(item => item.Type is not { TypeKind: TypeKind.Delegate }))
                    {
                        Store(body, collection, item, item.Type);
                    }
                }

                if (NativeThings.IsRelease(invocation.TargetMethod))
                {
                    _released.Enqueue(new KeyValuePair<OwnershipBody, IInvocationOperation>(body, invocation));
                }

                break;
            case IParameterReferenceOperation reference when IsCapture(reference, body.Member):
                Add(StoredSlot.Captured(reference.Parameter), new FieldWrite(ValueOrigin.From(reference.Parameter, _types.MarkOf(reference.Parameter)), reference.Parameter.Type));
                break;
        }
    }

    private void Store(OwnershipBody body, StoredSlot? slot, IOperation value, ITypeSymbol? valueType) => Store(body, slot, body.ValueOf(value), valueType);

    private void Store(OwnershipBody body, StoredSlot? slot, PointsTo value, ITypeSymbol? valueType)
    {
        if (slot is not null)
        {
            string? writer = IsInside(body.Member, slot.Holder) ? null : body.Member.ContainingType?.Name ?? body.Member.Name;
            Add(slot, new FieldWrite(body, value, valueType, writer));
        }
    }

    // Kept only for a slot that may hold a native thing or a Resource: any class of this compilation may turn out to be one.
    private void Add(StoredSlot slot, FieldWrite write)
    {
        if (_natives.Carries(slot.Type, IsSourceClass))
        {
            _writes.GetOrAdd(slot, _ => new ConcurrentQueue<FieldWrite>()).Enqueue(write);
        }
    }

    private bool IsSourceClass(INamedTypeSymbol type) => type.TypeKind == TypeKind.Class && WellKnownType.IsDeclaredInCompilation(type, _compilation);
}
