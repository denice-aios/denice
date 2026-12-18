// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The facts the Resource rule (DN0111) and the borrow rule (DN0112) share, gathered over one compilation: every value a
/// class stores in a field (<see cref="StoredSlot"/>) with where it came from (<see cref="ValueOrigins"/>), and DN0110's
/// own decision (<see cref="TypeFieldOwnership"/>) of which disposable fields each class owns. A disposable class owns a
/// disposable native thing it keeps (a SafeHandle, COM wrapper, Vortice, Skia or CefGlue object) when DN0110 owns the
/// field. Otherwise (a class that is not disposable, which DN0110 reads only as CA1001 does, or a native thing that is not
/// disposable: <c>nint</c>, a pointer, a Denice <c>Handle</c>, a COM interface, a collection of native things) a class
/// owns what it made (a creation, a call, an <c>out</c> argument) or was given through an <c>[Owned]</c> parameter. The
/// facts are complete at the compilation's end.
/// </summary>
internal sealed class ResourceFacts
{
    private readonly Compilation _compilation;
    private readonly DisposalTypes _types;
    private readonly NativeThings _natives;
    private readonly ConcurrentDictionary<StoredSlot, ConcurrentQueue<StoredWrite>> _writes = new();
    private readonly ConcurrentDictionary<INamedTypeSymbol, TypeFieldOwnership> _ownership = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<INamedTypeSymbol, bool> _holders = new(SymbolEqualityComparer.Default);

    private ResourceFacts(Compilation compilation, DisposalTypes types)
    {
        _compilation = compilation;
        _types = types;
        _natives = NativeThings.Of(compilation);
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
        return facts;
    }

    /// <summary>Returns every class the Resource rule makes a Resource, with what it owns. Call at the compilation's end.</summary>
    /// <returns>The Resources.</returns>
    public IReadOnlyList<ResourceType> Resources()
    {
        var owned = new Dictionary<INamedTypeSymbol, List<string>>(SymbolEqualityComparer.Default);
        foreach (INamedTypeSymbol holder in _holders.Keys)
        {
            owned[holder] = _natives.OwnsItsHandle(holder) ? new List<string> { "the handle it boxes (a SafeHandle or CriticalHandle)" } : new List<string>();
        }

        foreach (KeyValuePair<StoredSlot, ConcurrentQueue<StoredWrite>> slot in _writes.Where(slot => !slot.Key.IsStatic && _natives.Carries(slot.Key.Type)))
        {
            if (owned.TryGetValue(slot.Key.Holder, out List<string>? reasons) && OwnedBy(slot.Key, slot.Value) is { } reason)
            {
                reasons.Add("'" + slot.Key.Name + "' (" + reason + ")");
            }
        }

        return owned
            .Where(holder => holder.Value.Count > 0)
            .Select(holder => new ResourceType(holder.Key, holder.Value.Distinct(StringComparer.Ordinal).ToArray(), _types.IsDisposable(holder.Key)))
            .ToArray();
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
        foreach (KeyValuePair<StoredSlot, ConcurrentQueue<StoredWrite>> slot in _writes)
        {
            if (!_holders.ContainsKey(slot.Key.Holder) || _natives.OwnsItsHandle(slot.Key.Holder) || !_natives.Carries(slot.Key.Type, resourceTypes)
                || _types.MarkOf(slot.Key.Marked) == OwnershipMark.Borrowed || _types.MarkOf(slot.Key.Symbol) == OwnershipMark.Borrowed)
            {
                continue;
            }

            string[] handed = slot.Value
                .Where(write => write.Origin.Kind == ValueOriginKind.Handed && Counts(write, resourceTypes))
                .Select(write => write.Origin.Detail)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(detail => detail, StringComparer.Ordinal)
                .ToArray();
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

    private void OnType(SymbolStartAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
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
                Add(slot, ValueOrigin.From(parameter, _types.MarkOf(parameter)), parameter.Type);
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
                Add(StoredSlot.Captured(reference.Parameter), ValueOrigin.From(reference.Parameter, _types.MarkOf(reference.Parameter)), reference.Parameter.Type);
                break;
        }
    }

    // An out argument is filled by the call; a ref argument (Interlocked.Exchange, Volatile.Write) stores the call's
    // 'value' argument, or, with none, what the call fills.
    private void StoreArgument(OperationAnalysisContext context, StoredSlot slot, IArgumentOperation argument)
    {
        if (argument.Parent is not IInvocationOperation call)
        {
            return;
        }

        if (argument.Parameter?.RefKind == RefKind.Ref && call.Arguments.FirstOrDefault(other => string.Equals(other.Parameter?.Name, "value", StringComparison.Ordinal)) is { } value)
        {
            Store(context, slot, value.Value, null);
            return;
        }

        Store(slot, ValueOrigin.Created("out argument of " + ValueOrigins.MakerOf(call)), null, context.ContainingSymbol);
    }

    private void Store(OperationAnalysisContext context, StoredSlot? slot, IOperation value, ITypeSymbol? valueType)
    {
        if (slot is null)
        {
            return;
        }

        foreach (ValueOrigin origin in ValueOrigins.Of(value, _types, _natives, slot.Holder))
        {
            Store(slot, origin, valueType, context.ContainingSymbol);
        }
    }

    // A value another type writes into the holder's field was handed in, whatever that type made it from.
    private void Store(StoredSlot slot, ValueOrigin origin, ITypeSymbol? valueType, ISymbol containing) =>
        Add(slot, IsInside(containing, slot.Holder) ? origin : ValueOrigin.Handed("a write in " + (containing.ContainingType?.Name ?? containing.Name)), valueType);

    // Kept only for a slot that may hold a native thing or a Resource: any class of this compilation may turn out to be one.
    private void Add(StoredSlot slot, ValueOrigin origin, ITypeSymbol? valueType)
    {
        if (_natives.Carries(slot.Type, IsSourceClass))
        {
            _writes.GetOrAdd(slot, _ => new ConcurrentQueue<StoredWrite>()).Enqueue(new StoredWrite(origin, valueType));
        }
    }

    private bool IsSourceClass(INamedTypeSymbol type) => type.TypeKind == TypeKind.Class && WellKnownType.IsDeclaredInCompilation(type, _compilation);
}
