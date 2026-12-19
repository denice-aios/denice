// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Recognizes a native callback, for the callback hand-off report (DN0117): a method marked
/// <c>[UnmanagedCallersOnly]</c> (<see cref="NativeInteropUse.IsUnmanagedCallersOnly"/>), or a delegate handed to native
/// code as a function pointer: a method or lambda converted to a delegate that is passed straight to a P/Invoke
/// (<see cref="PInvoke.IsPInvoke"/>) or to <c>Marshal.GetFunctionPointerForDelegate</c>.
/// </summary>
internal static class NativeCallbacks
{
    private const string GetFunctionPointerForDelegate = "GetFunctionPointerForDelegate";

    /// <summary>Gets a value indicating whether a method is an <c>[UnmanagedCallersOnly]</c> callback.</summary>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal static bool IsUnmanagedCallersOnly(IMethodSymbol method) => NativeInteropUse.IsUnmanagedCallersOnly(method);

    /// <summary>Gets a value indicating whether a delegate is handed to native code as a function pointer: passed (through
    /// conversions) as an argument of a P/Invoke or of <c>Marshal.GetFunctionPointerForDelegate</c>.</summary>
    /// <param name="creation">The delegate creation.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal static bool IsHandedToNative(IDelegateCreationOperation creation)
    {
        IOperation current = creation;
        while (current.Parent is IConversionOperation or IDelegateCreationOperation)
        {
            current = current.Parent;
        }

        return current.Parent is IArgumentOperation { Parent: IInvocationOperation call }
            && (PInvoke.IsPInvoke(call.TargetMethod)
                || (NativeInteropUse.IsMarshalUse(call.TargetMethod.ContainingType) && string.Equals(call.TargetMethod.Name, GetFunctionPointerForDelegate, StringComparison.Ordinal)));
    }
}
