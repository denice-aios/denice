// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The facts the Resource rule (DN0114) and the borrow rule (DN0115) share, gathered over one compilation: every value a
/// class stores in a field (<see cref="StoredSlot"/>) with where it came from (<see cref="ValueOrigins"/>), and DN0110's
/// own decision (<see cref="TypeFieldOwnership"/>) of which disposable fields each class owns. A disposable class owns a
/// disposable native thing it keeps (a SafeHandle, COM wrapper, Vortice, Skia or CefGlue object) when DN0110 owns the
/// field. Otherwise (a class that is not disposable, which DN0110 reads only as CA1001 does, or a native thing that is not
/// disposable: <c>nint</c>, a pointer, a Denice <c>Handle</c>, a COM interface, a collection of native things) a class
/// owns what it made (a creation, a call, an <c>out</c> argument) or was given through an <c>[Owned]</c> parameter; a raw
/// native value (<c>nint</c>, <c>nuint</c>, a pointer) only from a native creation, followed through calls as
/// <see cref="ValueOrigins"/> reads it. It also finds, for each slot, the calls that release what it holds (a call named
/// close, free, release, destroy... given the slot's value, or made on it). Writes are read for their origins at the
/// compilation's end, once every method's outputs are known.
/// </summary>
internal sealed class ResourceFacts
{
    private readonly Compilation _compilation;
    private readonly DisposalTypes _types;
    private readonly NativeThings _natives;
    private readonly ConcurrentDictionary<StoredSlot, ConcurrentQueue<PendingWrite>> _writes = new();
    private readonly ConcurrentDictionary<StoredSlot, ConcurrentQueue<string>> _releases = new();
    private readonly ConcurrentDictionary<StoredSlot, ConcurrentQueue<ISymbol>> _releasedIn = new();
    private readonly ConcurrentQueue<KeyValuePair<IOperation, ISymbol>> _released = new();
    private readonly MethodOutputs _outputs = new();
    private readonly Lazy<Dictionary<StoredSlot, StoredWrite[]>> _resolved;
    private readonly ConcurrentDictionary<INamedTypeSymbol, TypeFieldOwnership> _ownership = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<INamedTypeSymbol, bool> _holders = new(SymbolEqualityComparer.Default);

    private ResourceFacts(Compilation compilation, DisposalTypes types)
    {
        _compilation = compilation;
        _types = types;
        _natives = NativeThings.Of(compilation);
        _resolved = new Lazy<Dictionary<StoredSlot, StoredWrite[]>>(Resolve);
    }

    /// <summary>Starts gathering the facts of a compilation and registers what they read.</summary>
    /// <param name="context">The compilation start context.</param>
    /// <returns>The facts, or null when the compilation has no <see cref="IDisposable"/> (DN0110 then does not run).</returns>
    public static ResourceFacts? Start(CompilationStartAnalysisContext context)
    {
        if (DisposalTypes.Of(context.Compilation) is not { } types)
        {
            return null;
        }

        var facts = new ResourceFacts(context.Compilation, types);
        context.RegisterSymbolStartAction(facts.OnType, SymbolKind.NamedType);
        context.RegisterOperationAction(
            facts.OnWrite,
            OperationKind.SimpleAssignment,
            OperationKind.CoalesceAssignment,
            OperationKind.FieldInitializer,
            OperationKind.PropertyInitializer,
            OperationKind.Argument,
            OperationKind.Invocation,
            OperationKind.ParameterReference);
        context.RegisterOperationAction(facts.OnRelease, OperationKind.Invocation);
        context.RegisterOperationAction(operation => facts._outputs.OnOperation(operation.Operation, operation.ContainingSymbol), MethodOutputs.Kinds);
        return facts;
    }

    /// <summary>Returns how the reports name a slot: its name and type.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The name.</returns>
    public static string Describe(StoredSlot slot) =>
        "'" + slot.Name + "' of type '" + slot.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + "'";

    /// <summary>Returns every class the Resource rule makes a Resource, with what it owns. Call at the compilation's end.</summary>
    /// <returns>The Resources.</returns>
    public IReadOnlyList<ResourceType> Resources()
    {
        var owned = new Dictionary<INamedTypeSymbol, List<string>>(SymbolEqualityComparer.Default);
        foreach (INamedTypeSymbol holder in _holders.Keys)
        {
            owned[holder] = _natives.OwnsItsHandle(holder) ? new List<string> { "the handle it boxes (a SafeHandle or CriticalHandle)" } : new List<string>();
        }

        foreach (KeyValuePair<StoredSlot, StoredWrite[]> slot in InstanceNativeSlots())
        {
            if (owned.TryGetValue(slot.Key.Holder, out List<string>? reasons) && OwnedBy(slot.Key, slot.Value) is { } reason)
            {
                reasons.Add(Describe(slot.Key) + " (" + reason + "; " + ReleaseOf(slot.Key) + ")");
            }
        }

        return owned
            .Where(holder => holder.Value.Count > 0)
            .Select(holder => new ResourceType(holder.Key, holder.Value.Distinct(StringComparer.Ordinal).OrderBy(reason => reason, StringComparer.Ordinal).ToArray(), _types.IsDisposable(holder.Key)))
            .ToArray();
    }

    /// <summary>
    /// Returns every slot of every type that may hold a native thing, with where each value written to it came from (the
    /// native-value confinement rule, DN0113, reads the raw ones). Call at the compilation's end.
    /// </summary>
    /// <returns>The slots and their writes.</returns>
    public IReadOnlyDictionary<StoredSlot, StoredWrite[]> Slots() => _resolved.Value;

    /// <summary>Returns the methods that release what a slot holds (a call named close, free, release, destroy... given
    /// the slot's value, or made on it). Call at the compilation's end.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The methods the releasing calls are made in.</returns>
    public IEnumerable<ISymbol> ReleasedIn(StoredSlot slot) =>
        _releasedIn.TryGetValue(slot, out ConcurrentQueue<ISymbol>? methods) ? methods : Enumerable.Empty<ISymbol>();
    /// Returns the native calls (P/Invokes and native allocators) whose result some release call ends: a call named close,
    /// free, release, destroy... given a value (or a field) whose origin, followed through calls and handle boxes, is that
    /// native call. Call at the compilation's end.
    /// </summary>
    /// <returns>The native calls a release is paired with.</returns>
    public ISet<IMethodSymbol> ReleasedMakers()
    {
        var makers = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (KeyValuePair<IOperation, ISymbol> released in _released)
        {
            IEnumerable<ValueOrigin> origins = ReleasedSlotOf(released.Key, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)) is { } slot
                ? SlotOrigins(slot)
                : ValueOrigins.OfAnyNative(released.Key, _types, _natives, _outputs, released.Value.ContainingType);
            makers.UnionWith(origins.Select(origin => origin.Maker).OfType<IMethodSymbol>());
        }

        return makers;
    }

    /// <summary>
    /// Returns every slot of a class that keeps a native thing it neither owns nor was handed, as far as the rule can tell:
    /// a raw native value from a call it cannot follow. Call at the compilation's end.
    /// </summary>
    /// <returns>The slots, named as the reports name them, each with why it cannot be decided.</returns>
    public IEnumerable<KeyValuePair<StoredSlot, string[]>> Undecided()
    {
        foreach (KeyValuePair<StoredSlot, StoredWrite[]> slot in InstanceNativeSlots())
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
        Func<INamedTypeSymbol, bool> resourceTypes = resourceSet.Contains;
        foreach (KeyValuePair<StoredSlot, StoredWrite[]> slot in _resolved.Value)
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

    // The keys of an indexer write (dictionary[key] = value): a native key is kept as the value is.
    private static IEnumerable<IOperation> KeysOf(IOperation target) => target is IPropertyReferenceOperation { Arguments.IsEmpty: false } indexer
        ? indexer.Arguments.Select(argument => argument.Value)
        : Enumerable.Empty<IOperation>();

    private static bool IsDirect(IOperation target) => target is IConversionOperation conversion
        ? IsDirect(conversion.Operand)
        : target is IFieldReferenceOperation or IPropertyReferenceOperation { Arguments.IsEmpty: true };

    private static bool IsCapture(IParameterReferenceOperation reference, ISymbol containing) =>
        StoredSlot.IsPrimaryConstructorParameter(reference.Parameter)
        && !reference.Parameter.ContainingType.IsRecord
        && containing is IMethodSymbol method
        && !SymbolEqualityComparer.Default.Equals(method, reference.Parameter.ContainingSymbol);

    // The slot a released value was read from: the field itself, its value (handle.Value), what Interlocked.Exchange took
    // out of it, or a local the method read it into.
    private static StoredSlot? ReleasedSlotOf(IOperation value, HashSet<ILocalSymbol> visited)
    {
        switch (value)
        {
            case IConversionOperation conversion:
                return ReleasedSlotOf(conversion.Operand, visited);
            case IFieldReferenceOperation or IPropertyReferenceOperation { Arguments.IsEmpty: true } when SlotOf(value) is { } slot:
                return slot;
            case IPropertyReferenceOperation { Instance: { } instance }:
                return ReleasedSlotOf(instance, visited);
            case IInvocationOperation { TargetMethod.Name: "Exchange" or "CompareExchange" } exchange when exchange.Arguments.Length > 0:
                return ReleasedSlotOf(exchange.Arguments[0].Value, visited);
            case ILocalReferenceOperation local when visited.Add(local.Local):
                return RootOf(local).DescendantsAndSelf().OfType<IVariableDeclaratorOperation>()
                    .Where(declarator => SymbolEqualityComparer.Default.Equals(declarator.Symbol, local.Local) && declarator.Initializer is not null)
                    .Select(declarator => ReleasedSlotOf(declarator.Initializer!.Value, visited))
                    .FirstOrDefault(slot => slot is not null);
            default:
                return null;
        }
    }

    private static IOperation RootOf(IOperation operation)
    {
        while (operation.Parent is { } parent)
        {
            operation = parent;
        }

        return operation;
    }

    // A call that puts its arguments into the collection it is called on: CA2000's collection add, or a queue's, stack's
    // or list's Enqueue, Push or Insert.
    private bool IsPut(IMethodSymbol method) =>
        _types.IsCollectionAdd(method) || method.Name is "Enqueue" or "Push" or "Insert";

    private bool Counts(StoredWrite write, Func<INamedTypeSymbol, bool>? resourceTypes) =>
        write.ValueType is null || _natives.Carries(write.ValueType, resourceTypes);

    // Why the holder owns a native thing kept in a slot. For a disposable field of a disposable class it is DN0110's own
    // decision (CA2213's flow: an object the class created, or an [Owned] parameter's); DN0110 reads a class that is not
    // disposable only as CA1001 does (a `new` assigned to the field), so there, and for a native thing that is not
    // disposable, it is a value the class made (a creation, a call, an out argument) or got through an [Owned] parameter.
    private string? OwnedBy(StoredSlot slot, IEnumerable<StoredWrite> writes)
    {
        if (slot.Symbol is IFieldSymbol field && _types.IsDisposable(field.Type)
            && _ownership.TryGetValue(slot.Holder, out TypeFieldOwnership? ownership) && ownership.IsDisposable)
        {
            FieldSource? source = ownership.Owned().FirstOrDefault(owned => SymbolEqualityComparer.Default.Equals(owned.Key, field)).Value;
            if (source?.OwnedParameter is { } parameter)
            {
                return "[Owned] parameter '" + parameter.Name + "'";
            }

            return source is null ? null : "created";
        }

        return writes.FirstOrDefault(write => write.Origin.IsOwned && Counts(write, null))?.Origin.Detail;
    }

    private string[] DetailsOf(IEnumerable<StoredWrite> writes, ValueOriginKind kind, Func<INamedTypeSymbol, bool>? resourceTypes) =>
        writes
            .Where(write => write.Origin.Kind == kind && Counts(write, resourceTypes))
            .Select(write => write.Origin.Detail)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(detail => detail, StringComparer.Ordinal)
            .ToArray();

    private IEnumerable<KeyValuePair<StoredSlot, StoredWrite[]>> InstanceNativeSlots() =>
        _resolved.Value.Where(slot => !slot.Key.IsStatic && _holders.ContainsKey(slot.Key.Holder) && _natives.Carries(slot.Key.Type));

    private IEnumerable<ValueOrigin> SlotOrigins(StoredSlot slot) =>
        _writes.TryGetValue(slot, out ConcurrentQueue<PendingWrite>? writes) ? writes.SelectMany(write => OriginsOf(write, slot.Holder)) : Enumerable.Empty<ValueOrigin>();

    private IEnumerable<ValueOrigin> OriginsOf(PendingWrite write, INamedTypeSymbol holder) =>
        write.Value is { } value ? ValueOrigins.OfAnyNative(value, _types, _natives, _outputs, holder) : new[] { write.Origin! };

    private string ReleaseOf(StoredSlot slot) =>
        _releases.TryGetValue(slot, out ConcurrentQueue<string>? releases)
            ? "released by " + string.Join(", ", releases.Distinct(StringComparer.Ordinal).OrderBy(release => release, StringComparer.Ordinal))
            : "no release found";

    // Reads every pending write for its origins, once, at the compilation's end; a value another class wrote into the
    // holder's field was handed in, whatever that class made it from.
    private Dictionary<StoredSlot, StoredWrite[]> Resolve() =>
        _writes.ToDictionary(
            slot => slot.Key,
            slot => slot.Value.SelectMany(write => (write.Origin is { } known ? new[] { known } : ValueOrigins.Of(write.Value!, _types, _natives, _outputs, slot.Key.Holder))
                .Select(origin => new StoredWrite(write.Writer is null ? origin : ValueOrigin.Handed("a write in " + write.Writer), write.ValueType))).ToArray());

    private void OnType(SymbolStartAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (WellKnownType.IsDeclaredInCompilation(type, _compilation))
        {
            _outputs.AddType(type);
        }

        if (type.TypeKind != TypeKind.Class || !WellKnownType.IsDeclaredInCompilation(type, _compilation)
            || (_natives.IsHandleBox(type) && !_natives.OwnsItsHandle(type)))
        {
            return;
        }

        _holders[type] = true;
        if (TypeFieldOwnership.Begin(context, _types) is { } ownership)
        {
            _ownership[type] = ownership;
        }

        if (type.IsRecord)
        {
            AddPositionalProperties(type);
        }
    }

    // A positional record property is set from its parameter by the compiler, with no operation to read.
    private void AddPositionalProperties(INamedTypeSymbol record)
    {
        foreach (IPropertySymbol property in record.GetMembers().OfType<IPropertySymbol>())
        {
            if (StoredSlot.PositionalParameterOf(property) is { } parameter && StoredSlot.Of(property) is { } slot)
            {
                Add(slot, new PendingWrite(null, ValueOrigin.From(parameter, _types.MarkOf(parameter)), parameter.Type, null));
            }
        }
    }

    private void OnWrite(OperationAnalysisContext context)
    {
        switch (context.Operation)
        {
            case IAssignmentOperation assignment when assignment is ISimpleAssignmentOperation or ICoalesceAssignmentOperation:
                Store(context, SlotOf(assignment.Target), assignment.Value, IsDirect(assignment.Target) ? null : assignment.Value.Type);
                foreach (IOperation key in KeysOf(assignment.Target))
                {
                    Store(context, SlotOf(assignment.Target), key, key.Type);
                }

                break;
            case IFieldInitializerOperation initializer:
                foreach (IFieldSymbol field in initializer.InitializedFields)
                {
                    Store(context, StoredSlot.Of(field), initializer.Value, null);
                }

                break;
            case IPropertyInitializerOperation initializer:
                foreach (IPropertySymbol property in initializer.InitializedProperties)
                {
                    Store(context, StoredSlot.Of(property), initializer.Value, null);
                }

                break;
            case IArgumentOperation { Parameter.RefKind: RefKind.Out or RefKind.Ref } argument when IsDirect(argument.Value) && SlotOf(argument.Value) is { } slot:
                StoreArgument(context, slot, argument);
                break;
            case IInvocationOperation invocation when IsPut(invocation.TargetMethod) && SlotOf(invocation.Instance) is { } slot:
                foreach (IOperation item in invocation.Arguments.Select(item => item.Value).Where(item => item.Type is not { TypeKind: TypeKind.Delegate }))
                {
                    Store(context, slot, item, item.Type);
                }

                break;
            case IParameterReferenceOperation reference when IsCapture(reference, context.ContainingSymbol):
                Add(StoredSlot.Captured(reference.Parameter), new PendingWrite(null, ValueOrigin.From(reference.Parameter, _types.MarkOf(reference.Parameter)), reference.Parameter.Type, null));
                break;
        }
    }

    // An out argument is filled by the call; a ref argument (Interlocked.Exchange, Volatile.Write) stores the call's
    // 'value' argument, or, with none, what the call fills.
    private void StoreArgument(OperationAnalysisContext context, StoredSlot slot, IArgumentOperation argument)
    {
        if (argument.Parameter?.RefKind == RefKind.Ref && argument.Parent is IInvocationOperation call
            && call.Arguments.FirstOrDefault(other => string.Equals(other.Parameter?.Name, "value", StringComparison.Ordinal)) is { } value)
        {
            Store(context, slot, value.Value, null);
            return;
        }

        Store(context, slot, argument, null);
    }

    private void Store(OperationAnalysisContext context, StoredSlot? slot, IOperation value, ITypeSymbol? valueType)
    {
        if (slot is not null)
        {
            string? writer = IsInside(context.ContainingSymbol, slot.Holder) ? null : context.ContainingSymbol.ContainingType?.Name ?? context.ContainingSymbol.Name;
            Add(slot, new PendingWrite(value, null, valueType, writer));
        }
    }

    // Kept only for a slot that may hold a native thing or a Resource: any class of this compilation may turn out to be one.
    private void Add(StoredSlot slot, PendingWrite write)
    {
        if (_natives.Carries(slot.Type, IsSourceClass))
        {
            _writes.GetOrAdd(slot, _ => new ConcurrentQueue<PendingWrite>()).Enqueue(write);
        }
    }

    // A call named close, free, release, destroy... that is given a slot's value, or is made on it, releases the slot.
    private void OnRelease(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        if (!NativeThings.IsRelease(call.TargetMethod))
        {
            return;
        }

        foreach (IOperation value in call.Arguments.Select(argument => argument.Value).Append(call.Instance).OfType<IOperation>())
        {
            _released.Enqueue(new KeyValuePair<IOperation, ISymbol>(value, context.ContainingSymbol));
        }

        string release = call.TargetMethod.Name + " in " + context.ContainingSymbol.Name;
        StoredSlot[] given = call.Arguments.Select(argument => argument.Value).Append(call.Instance).OfType<IOperation>()
            .Select(value => ReleasedSlotOf(value, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)))
            .OfType<StoredSlot>()
            .Distinct()
            .ToArray();

        // A release given several slots (eglDestroyContext(display, context)) releases the one its name names, when it
        // names one.
        StoredSlot[] named = given.Where(slot => call.TargetMethod.Name.IndexOf(slot.Name.TrimStart('_'), StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
        foreach (StoredSlot slot in given.Length > 1 && named.Length > 0 ? named : given)
        {
            _releases.GetOrAdd(slot, _ => new ConcurrentQueue<string>()).Enqueue(release);
            _releasedIn.GetOrAdd(slot, _ => new ConcurrentQueue<ISymbol>()).Enqueue(context.ContainingSymbol);
        }
    }

    private bool IsSourceClass(INamedTypeSymbol type) => type.TypeKind == TypeKind.Class && WellKnownType.IsDeclaredInCompilation(type, _compilation);
}
