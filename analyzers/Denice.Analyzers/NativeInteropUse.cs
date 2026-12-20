// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The single recognizer for native use — every rule that confines native interop shares this ONE detector (LESSON 1,
/// DRY), so a change to what counts as a native use is made once and every rule moves with it. It recognizes the six
/// shapes of <see cref="NativeUseShape"/> (core-layering design §2): a P/Invoke declaration or call, a <c>Marshal</c>
/// member, any <c>NativeLibrary</c> member, a function-pointer invocation, the address of an
/// <c>[UnmanagedCallersOnly]</c> method, and a <c>ComWrappers</c> creation; and, for a <c>NativeLibrary.Load</c>, the
/// constant library it names. The recognition is pure surface; which OWNER may make the use is the caller's policy.
/// <para>
/// It is also the one definition of native WORK the build's types scan (eng/located-types) counts as a use
/// (<see cref="IsNativeMemberUse"/>): these shapes, and a use of the GPU and media surface DN0104 confines
/// (<see cref="HardwareInteropProfile"/>). A call on a SkiaSharp drawing type (<c>SK*</c>) is not native use. What it is to
/// HOLD a native thing is <see cref="NativeDefinition"/>.
/// </para>
/// </summary>
internal static class NativeInteropUse
{
    private const string NativeLibraryTypeName = "NativeLibrary";

    /// <summary>
    /// Gets a value indicating whether <paramref name="member"/> is a call to a native P/Invoke method — one declared
    /// with <c>[DllImport]</c> or <c>[LibraryImport]</c> (the raw syscall site; DN0008 catches only the declaration).
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <returns><see langword="true"/> when the member is a P/Invoke method.</returns>
    internal static bool IsPInvokeCall(ISymbol member) =>
        member is IMethodSymbol method && PInvoke.IsPInvoke(method);

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is <c>System.Runtime.InteropServices.Marshal</c> — any
    /// use of a <c>Marshal</c> member.
    /// </summary>
    /// <param name="type">The type that declares the referenced member.</param>
    /// <returns><see langword="true"/> when the declaring type is <c>Marshal</c>.</returns>
    internal static bool IsMarshalUse(INamedTypeSymbol type) =>
        WellKnownType.Is(type, KnownNamespaces.SystemRuntimeInteropServices, "Marshal");

    /// <summary>
    /// Gets a value indicating whether the member use is a native P/Invoke call site OR a <c>Marshal</c> use — the
    /// native-interop family DN0101 confines to an owner where the native owner table is not yet enforced. A caller that
    /// must distinguish the two shapes calls <see cref="IsPInvokeCall"/> and <see cref="IsMarshalUse"/> directly.
    /// </summary>
    /// <param name="member">The referenced member.</param>
    /// <param name="type">The type that declares the referenced member.</param>
    /// <returns><see langword="true"/> when the use is a P/Invoke call or a <c>Marshal</c> use.</returns>
    internal static bool IsNativeUse(ISymbol member, INamedTypeSymbol type) =>
        IsPInvokeCall(member) || IsMarshalUse(type);

    /// <summary>
    /// Classifies a member use (an invocation, object creation, or property/field/method reference) as one of the native
    /// shapes a member use can take. A function-pointer invocation has no member and is recognized by its operation kind.
    /// </summary>
    /// <param name="operation">The member-use operation, or <see langword="null"/> when the caller has none (then neither
    /// shape that turns on the operation's kind can match).</param>
    /// <param name="member">The referenced member.</param>
    /// <param name="type">The type that declares the referenced member.</param>
    /// <returns>The shape, or <see cref="NativeUseShape.None"/> when the use is not native.</returns>
    internal static NativeUseShape Classify(IOperation? operation, ISymbol member, INamedTypeSymbol type)
    {
        if (IsPInvokeCall(member))
        {
            return NativeUseShape.PInvoke;
        }

        if (IsMarshalUse(type))
        {
            return NativeUseShape.Marshal;
        }

        if (WellKnownType.Is(type, KnownNamespaces.SystemRuntimeInteropServices, NativeLibraryTypeName))
        {
            return NativeUseShape.NativeLibrary;
        }

        if (operation is IMethodReferenceOperation && IsUnmanagedCallersOnly(member))
        {
            return NativeUseShape.UnmanagedCallersOnlyAddress;
        }

        return operation is IObjectCreationOperation && IsComWrappers(type)
            ? NativeUseShape.ComWrappersCreation
            : NativeUseShape.None;
    }

    /// <summary>
    /// Gets a value indicating whether a member use is native work: one of the shapes of <see cref="Classify"/>, or a use of
    /// a member of a GPU or media type of any operating system's <see cref="HardwareInteropProfile"/> (SkiaSharp
    /// <c>GR*</c>; the Vortice Direct3D11, DXGI and Media Foundation types), which DN0104 confines to the OS's native
    /// assembly. A function-pointer invocation has no member; the caller recognizes it by its operation kind.
    /// </summary>
    /// <param name="operation">The member-use operation, or <see langword="null"/> when the caller has none.</param>
    /// <param name="member">The referenced member.</param>
    /// <param name="type">The type that declares the referenced member.</param>
    /// <returns><see langword="true"/> when the use is native work.</returns>
    internal static bool IsNativeMemberUse(IOperation? operation, ISymbol member, INamedTypeSymbol type) =>
        Classify(operation, member, type) != NativeUseShape.None || HardwareInteropProfile.All.Any(profile => profile.IsGpuType(type));

    /// <summary>
    /// Gets a value indicating whether a <c>NativeLibrary</c> member use loads a library (<c>Load</c>/<c>TryLoad</c>), and
    /// if so the library its first argument names as a compile-time constant.
    /// </summary>
    /// <param name="operation">The member-use operation on <c>NativeLibrary</c>.</param>
    /// <param name="member">The referenced member.</param>
    /// <param name="constantLibrary">The constant library the load names, or <see langword="null"/> when the argument is
    /// not a constant (or the load is referenced as a method group, with no argument).</param>
    /// <returns><see langword="true"/> when the member is a load.</returns>
    internal static bool IsLibraryLoad(IOperation operation, ISymbol member, out string? constantLibrary)
    {
        constantLibrary = null;
        if (member.Name is not ("Load" or "TryLoad"))
        {
            return false;
        }

        if (operation is IInvocationOperation invocation)
        {
            IArgumentOperation? first = invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0);
            if (first?.Value.ConstantValue is { HasValue: true, Value: string library })
            {
                constantLibrary = library;
            }
        }

        return true;
    }

    private static bool IsUnmanagedCallersOnly(ISymbol member) =>
        member.GetAttributes().Any(attribute =>
            WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "UnmanagedCallersOnlyAttribute"));

    private static bool IsComWrappers(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (WellKnownType.Is(current, KnownNamespaces.SystemRuntimeInteropServices, "ComWrappers"))
            {
                return true;
            }
        }

        return false;
    }
}
