// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// DN0118's one list of members outside our own code that allocate no managed memory, so code marked
/// <c>[AllocationFree]</c> may call them: each entry names its type (metadata name), its members and why they allocate
/// nothing, for every implementation the app runs when the member is virtual. Nothing is allowed by namespace; a member not
/// listed here is reported where it is called.
/// </summary>
internal static class AllocationFreeLibrary
{
    private const string Constructor = ".ctor";

    private const string Length = "get_Length";

    private const string OnlyToThrow = "allocates only to throw";

    private static readonly (string Type, string[] Members, string Reason)[] Entries =
    [
        ("System.Math", ["Abs", "Max", "Min", "Clamp", "Sqrt", "Floor", "Ceiling", "Round", "Truncate", "Sign", "Sin", "Cos", "Tan", "Atan", "Atan2", "Acos", "Asin", "Pow", "Exp", "Log", "Log2", "Log10", "FusedMultiplyAdd", "BigMul", "DivRem", "CopySign"], "arithmetic on values"),
        ("System.MathF", ["Abs", "Max", "Min", "Sqrt", "Floor", "Ceiling", "Round", "Truncate", "Sign", "Sin", "Cos", "Tan", "Atan", "Atan2", "Acos", "Asin", "Pow", "Exp", "Log", "FusedMultiplyAdd", "CopySign"], "arithmetic on values"),
        ("System.Span`1", [Constructor, "get_Item", Length, "get_IsEmpty", "get_Empty", "Slice", "CopyTo", "TryCopyTo", "Fill", "Clear", "op_Implicit", "GetEnumerator", "GetPinnableReference"], "a view over memory that already exists"),
        ("System.ReadOnlySpan`1", [Constructor, "get_Item", Length, "get_IsEmpty", "get_Empty", "Slice", "CopyTo", "TryCopyTo", "op_Implicit", "GetEnumerator", "GetPinnableReference"], "a view over memory that already exists"),
        ("System.Span`1+Enumerator", ["MoveNext", "get_Current"], "steps through the span's own memory"),
        ("System.ReadOnlySpan`1+Enumerator", ["MoveNext", "get_Current"], "steps through the span's own memory"),
        ("System.MemoryExtensions", ["AsSpan", "SequenceEqual(ReadOnlySpan<T>, ReadOnlySpan<T>) primitive", "SequenceEqual(Span<T>, ReadOnlySpan<T>) primitive", "IndexOf(ReadOnlySpan<T>, T) primitive", "IndexOf(Span<T>, T) primitive", "Contains(ReadOnlySpan<T>, T) primitive", "Contains(Span<T>, T) primitive"], "a view over, or a bit-for-bit read of, memory that already exists: AsSpan in every overload; the reads only for a primitive or an enum, with no comparer and no culture"),
        ("System.Index", [Constructor, "op_Implicit", "GetOffset", "FromStart", "FromEnd", "get_Value", "get_IsFromEnd"], "a value type's arithmetic"),
        ("System.Range", [Constructor, "get_Start", "get_End", "GetOffsetAndLength", "StartAt", "EndAt"], "a value type's arithmetic"),
        ("System.Threading.Volatile", ["Read", "Write"], "a memory-ordered read or write of a field"),
        ("System.Threading.Interlocked", ["CompareExchange", "Exchange", "Increment", "Decrement", "Add", "Read", "And", "Or"], "an atomic operation on a field"),
        ("System.Object", ["ReferenceEquals"], "compares two references"),
        ("System.String", ["op_Equality", "op_Inequality", "Equals(string)", "Equals(string, string)", Length, "get_Chars", "IsNullOrEmpty"], "compares (ordinally, the forms with no StringComparison) or reads an existing string"),
        ("System.ArgumentNullException", ["ThrowIfNull"], OnlyToThrow),
        ("System.ArgumentOutOfRangeException", ["ThrowIfNegative", "ThrowIfNegativeOrZero", "ThrowIfZero", "ThrowIfGreaterThan", "ThrowIfGreaterThanOrEqual", "ThrowIfLessThan", "ThrowIfLessThanOrEqual", "ThrowIfEqual", "ThrowIfNotEqual"], OnlyToThrow),
        ("System.ObjectDisposedException", ["ThrowIf"], OnlyToThrow),
        ("System.Runtime.ExceptionServices.ExceptionDispatchInfo", ["Throw"], OnlyToThrow),
        ("System.Type", ["op_Equality", "op_Inequality"], "compares two type handles"),
        ("System.Array", [Length], "reads the array's length"),
        ("System.Numerics.Vector`1", [Constructor, "get_Count", "get_Item", "CopyTo", "TryCopyTo", "op_Addition", "op_Subtraction", "op_Multiply", "op_Division", "op_UnaryNegation", "get_Zero", "get_One"], "SIMD arithmetic on a value type in registers"),
        ("System.Numerics.Vector", ["get_IsHardwareAccelerated", "Widen", "Narrow", "ConvertToSingle", "ConvertToInt32", "Min", "Max", "Abs", "SquareRoot", "Multiply", "Add", "Subtract"], "SIMD arithmetic on a value type in registers"),
        ("System.Runtime.InteropServices.GCHandle", ["ToIntPtr", "FromIntPtr", "get_Target", "get_IsAllocated"], "reads or converts a GC handle that already exists"),
        ("System.Runtime.InteropServices.Marshal", ["UnsafeAddrOfPinnedArrayElement"], "computes an address inside an array that is already pinned"),
        ("System.Nullable`1", ["get_HasValue", "get_Value", "GetValueOrDefault"], "reads a value type"),
        ("System.Collections.Concurrent.ConcurrentQueue`1", ["TryDequeue", "TryPeek", "get_IsEmpty"], "reads or takes an item already queued; only Enqueue makes the queue's segments"),
        ("System.Threading.SemaphoreSlim", ["Release()", "Release(int)", "Wait()", "Wait(int)", "Wait(TimeSpan)"], "dotnet/runtime SemaphoreSlim.MultiThreading.cs: WaitCore spins, then Monitor.Enter and WaitUntilCountOrTimeout's Monitor.Wait on m_lockObjAndDisposed, which the constructor makes; an uncancellable token's UnsafeRegister registers nothing; its async-waiter branch runs only while a WaitAsync is pending, which these never have; ReleaseCore counts and calls Monitor.Pulse"),
        ("System.Threading.EventWaitHandle", ["Set", "Reset"], "signals or clears an event that already exists"),
        ("System.TimeProvider", ["GetTimestamp", "get_TimestampFrequency"], "TimeProvider.System's read the monotonic clock, and the app's only other clock is the tests' fake, which is not checked"),
        ("System.TimeSpan", ["FromTicks", "FromMilliseconds", "FromSeconds", "FromMinutes", "get_Ticks", "get_TotalMilliseconds", "get_TotalSeconds"], "a value type's arithmetic"),
        ("System.Threading.AsyncLocal`1", ["get_Value"], "reads the value the flow's execution context already holds"),
    ];

    // Types of other assemblies whose static fields a marked path may read: each with why its static initialization
    // allocates nothing, or has already run before any marked path can start.
    private static readonly (string Type, string Reason)[] Statics =
    [
    ];

    private static readonly ILookup<string, Member> Members =
        Entries.SelectMany(entry => entry.Members.Select(member => Member.Parse(entry.Type, member))).ToLookup(member => member.Type, StringComparer.Ordinal);

    private static readonly HashSet<string> StaticTypes = new(Statics.Select(entry => entry.Type), StringComparer.Ordinal);

    /// <summary>
    /// Gets a value indicating whether a member outside our own code is on the list: by its name alone when the entry names
    /// no parameters (every overload, which the reason covers), or by its exact parameter types.
    /// </summary>
    /// <param name="method">The member as called, with its type arguments.</param>
    /// <returns>Whether it allocates nothing.</returns>
    internal static bool Allows(IMethodSymbol method) =>
        method.ContainingType is { } type && Members[MetadataName(type.OriginalDefinition)].Any(member => member.Matches(method));

    /// <summary>Gets a value indicating whether a marked path may read the static fields of a type of another assembly.</summary>
    /// <param name="type">The type.</param>
    /// <returns>Whether it is on the list.</returns>
    internal static bool AllowsStatics(INamedTypeSymbol type) => StaticTypes.Contains(MetadataName(type.OriginalDefinition));

    // A type's full metadata name: its namespace, its containing types joined with '+', and its own metadata name.
    private static string MetadataName(INamedTypeSymbol type)
    {
        string name = type.ContainingType is { } outer ? MetadataName(outer) + "+" + type.MetadataName : type.MetadataName;
        return type.ContainingType is null && type.ContainingNamespace is { IsGlobalNamespace: false } space ? space.ToDisplayString() + "." + name : name;
    }

    // One listed member: its name, and its parameter types when the entry names one overload; with "primitive" after them,
    // only for a type argument the runtime compares bit for bit (a primitive or an enum), with no comparer of its own.
    private sealed class Member
    {
        private static readonly SymbolDisplayFormat Parameter =
            SymbolDisplayFormat.MinimallyQualifiedFormat.RemoveMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        private Member(string type, string name, string? parameters, bool primitive)
        {
            Type = type;
            Name = name;
            Parameters = parameters;
            Primitive = primitive;
        }

        internal string Type { get; }

        private string Name { get; }

        private string? Parameters { get; }

        private bool Primitive { get; }

        internal static Member Parse(string type, string spec)
        {
            int open = spec.IndexOf('(');
            if (open < 0)
            {
                return new Member(type, spec, null, false);
            }

            int close = spec.IndexOf(')');
            return new Member(type, spec.Substring(0, open), spec.Substring(open + 1, close - open - 1), string.Equals(spec.Substring(close + 1).Trim(), "primitive", StringComparison.Ordinal));
        }

        internal bool Matches(IMethodSymbol method)
        {
            if (!string.Equals(method.Name, Name, StringComparison.Ordinal))
            {
                return false;
            }

            if (Parameters is null)
            {
                return true;
            }

            IMethodSymbol definition = (method.ReducedFrom ?? method).OriginalDefinition;
            string parameters = string.Join(", ", definition.Parameters.Select(parameter => parameter.Type.ToDisplayString(Parameter)));
            return string.Equals(parameters, Parameters, StringComparison.Ordinal)
                && (!Primitive || method.TypeArguments.All(IsComparedBitForBit));
        }

        private static bool IsComparedBitForBit(ITypeSymbol type) =>
            type.TypeKind == TypeKind.Enum || type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Double;
    }
}
