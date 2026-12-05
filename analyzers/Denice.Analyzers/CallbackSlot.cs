// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// A native callback slot, by Tim's "strict" rule: a <c>private static</c> field of a type whose every read is inside an
/// <c>[UnmanagedCallersOnly]</c> method of that same type. Writes (an assignment, <c>Volatile.Write(ref …)</c>, any
/// <c>Interlocked</c> call on it) may be anywhere. The operating system calls back with no .NET object, so the callback
/// finds its target there; nothing else may read it. One instance tracks the reads of one compilation: every field
/// reference is shown to <see cref="Observe"/>, and <see cref="IsSlot"/> is asked at compilation end.
/// </summary>
internal sealed class CallbackSlot
{
    private const string UnmanagedCallersOnly = "UnmanagedCallersOnlyAttribute";
    private const string Interlocked = "Interlocked";
    private const string Volatile = "Volatile";
    private const string VolatileWrite = "Write";

    private readonly ConcurrentDictionary<IFieldSymbol, bool> readOutsideCallback = new(SymbolEqualityComparer.Default);

    private readonly ConcurrentDictionary<IFieldSymbol, bool> readInCallback = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// Records one field reference: a read inside an <c>[UnmanagedCallersOnly]</c> method of the field's own type is what
    /// makes the field a slot, and a read anywhere else disqualifies it.
    /// </summary>
    /// <param name="context">The field reference's operation context.</param>
    internal void Observe(OperationAnalysisContext context)
    {
        var reference = (IFieldReferenceOperation)context.Operation;
        IFieldSymbol field = reference.Field.OriginalDefinition;
        if (!field.IsStatic || IsWrite(reference))
        {
            return;
        }

        if (InCallbackOf(context.ContainingSymbol, field.ContainingType))
        {
            readInCallback[field] = true;
        }
        else
        {
            readOutsideCallback[field] = true;
        }
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="field"/> is a callback slot: private, static, read inside an
    /// <c>[UnmanagedCallersOnly]</c> method of its own type, and read nowhere else. A field that is never read is not a
    /// slot. Ask once every reference has been observed.
    /// </summary>
    /// <param name="field">The static field.</param>
    /// <returns><see langword="true"/> when the field is a strict callback slot.</returns>
    internal bool IsSlot(IFieldSymbol field)
    {
        return field is { IsStatic: true, DeclaredAccessibility: Accessibility.Private }
            && readInCallback.ContainsKey(field.OriginalDefinition)
            && !readOutsideCallback.ContainsKey(field.OriginalDefinition);
    }

    private static bool InCallbackOf(ISymbol? containingSymbol, INamedTypeSymbol owner)
    {
        return containingSymbol is IMethodSymbol method
            && SymbolEqualityComparer.Default.Equals(method.ContainingType?.OriginalDefinition, owner.OriginalDefinition)
            && method.GetAttributes().Any(attribute =>
                WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, UnmanagedCallersOnly));
    }

    private static bool IsWrite(IFieldReferenceOperation reference)
    {
        if (reference.Parent is ISimpleAssignmentOperation assignment && ReferenceEquals(assignment.Target, reference))
        {
            return true;
        }

        return reference.Parent is IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out, Parent: IInvocationOperation invocation }
            && invocation.TargetMethod.ContainingType is { } called
            && (WellKnownType.Is(called, KnownNamespaces.SystemThreading, Interlocked)
                || (WellKnownType.Is(called, KnownNamespaces.SystemThreading, Volatile)
                    && string.Equals(invocation.TargetMethod.Name, VolatileWrite, StringComparison.Ordinal)));
    }
}
