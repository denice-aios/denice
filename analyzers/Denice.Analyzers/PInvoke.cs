// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Recognizes a native-interop (P/Invoke) method — one declared with <c>[DllImport]</c> or <c>[LibraryImport]</c>.
/// DN0008 confines the P/Invoke <em>declaration</em> to the per-OS platform libraries; this recognizes a
/// <em>call</em> to such a method, so DN0101 can keep the raw syscall site itself inside those libraries too.
/// </summary>
internal static class PInvoke
{
    /// <summary>The simple name of <c>System.Runtime.InteropServices.DllImportAttribute</c>. The single owner of
    /// this literal; <see cref="InteropOnlyInCrossPlatformLibrariesAnalyzer"/> references it rather than redeclaring
    /// it.</summary>
    internal const string DllImportAttributeName = "DllImportAttribute";

    /// <summary>The simple name of <c>System.Runtime.InteropServices.LibraryImportAttribute</c>. The single owner of
    /// this literal; <see cref="InteropOnlyInCrossPlatformLibrariesAnalyzer"/> references it rather than redeclaring
    /// it.</summary>
    internal const string LibraryImportAttributeName = "LibraryImportAttribute";

    /// <summary>
    /// The (namespace, name) identities of the two native-interop attributes — <c>DllImportAttribute</c> and
    /// <c>LibraryImportAttribute</c>, both in <see cref="KnownNamespaces.SystemRuntimeInteropServices"/>. The single
    /// owner of "which attributes are the interop attributes": <see cref="IsInteropAttribute"/> consumes it against a
    /// resolved <see cref="AttributeData.AttributeClass"/>, and <see cref="InteropOnlyInCrossPlatformLibrariesAnalyzer"/>
    /// consumes the same list against an <see cref="Microsoft.CodeAnalysis.CSharp.Syntax.AttributeSyntax"/> through
    /// <see cref="AttributeIdentity.IsAnyOf"/>,
    /// so neither spells the set a second time.
    /// </summary>
    internal static readonly ImmutableArray<(string Namespace, string Name)> InteropAttributes =
        ImmutableArray.Create(
            (KnownNamespaces.SystemRuntimeInteropServices, DllImportAttributeName),
            (KnownNamespaces.SystemRuntimeInteropServices, LibraryImportAttributeName));

    /// <summary>
    /// Gets a value indicating whether <paramref name="method"/> is a native-interop method — an <c>extern</c>
    /// <c>[DllImport]</c> method (which carries marshalling data) or a <c>[LibraryImport]</c> partial method.
    /// </summary>
    /// <param name="method">The method to test.</param>
    /// <returns><see langword="true"/> when the method is a P/Invoke declaration.</returns>
    internal static bool IsPInvoke(IMethodSymbol method)
    {
        return method.GetDllImportData() is not null || method.GetAttributes().Any(IsInteropAttribute);
    }

    /// <summary>
    /// Finds the applied interop attribute of a P/Invoke method and the native library it names (its first constructor
    /// argument). The single owner of "which library does this P/Invoke import", shared by DN0101's desktop allowance and
    /// DN0104's hardware confinement and the native owner table.
    /// </summary>
    /// <param name="method">The method to inspect.</param>
    /// <param name="import">The applied <c>[DllImport]</c> or <c>[LibraryImport]</c>, or <see langword="null"/> (always for a
    /// <c>[DllImport]</c> read from metadata, where it is a pseudo-attribute that survives only as import data).</param>
    /// <returns>The library the attribute or the metadata import data names, or <see langword="null"/> when the method imports none.</returns>
    internal static string? LibraryOf(IMethodSymbol method, out AttributeData? import)
    {
        import = method.GetAttributes().FirstOrDefault(IsInteropAttribute);
        if (import is not null)
        {
            return import.ConstructorArguments.Length > 0 && import.ConstructorArguments[0].Value is string library ? library : null;
        }

        return method.GetDllImportData()?.ModuleName;
    }

    /// <summary>
    /// Gets the native entry point a P/Invoke method binds to: the attribute's <c>EntryPoint</c> when it names one, the
    /// metadata import data's entry point for a <c>[DllImport]</c> read from metadata, and otherwise the method's own name.
    /// The single owner of "which symbol does this P/Invoke import", shared by DN0101's desktop allowance and the native
    /// owner table.
    /// </summary>
    /// <param name="method">The P/Invoke method.</param>
    /// <param name="import">The applied interop attribute <see cref="LibraryOf"/> found, or <see langword="null"/>.</param>
    /// <returns>The entry point name.</returns>
    internal static string EntryPointOf(IMethodSymbol method, AttributeData? import)
    {
        if (import is null)
        {
            return method.GetDllImportData()?.EntryPointName ?? method.Name;
        }

        foreach (var argument in import.NamedArguments)
        {
            if (argument.Key is "EntryPoint" && argument.Value.Value is string name)
            {
                return name;
            }
        }

        return method.Name;
    }

    private static bool IsInteropAttribute(AttributeData attribute)
    {
        return WellKnownType.IsAnyOf(attribute.AttributeClass, InteropAttributes);
    }
}
