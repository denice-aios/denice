// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports every native type a production assembly makes public. A native type is <c>nint</c> or <c>nuint</c>, a
/// pointer, a function pointer, a native struct (declared with <c>[StructLayout(LayoutKind.Sequential)]</c> or
/// <c>[StructLayout(LayoutKind.Explicit)]</c>, or holding an instance field of a native type), a native callback (a
/// delegate declared with <c>[UnmanagedFunctionPointer]</c>, or whose signature carries a native type), a COM interface
/// (declared with <c>[ComImport]</c> or <c>[GeneratedComInterface]</c>), or any type whose tree reaches one through a
/// generic argument, an array element or a pointer target.
/// <para>
/// Public means visible to another assembly: the symbol and every type containing it are public, protected or protected
/// internal. Reported are a public type that is itself native, and every native type in a public signature: a field,
/// property or event type, an indexer, method, constructor or operator parameter or return, a public delegate's
/// signature, and a public type's base type or implemented interface. There are no exceptions; an override whose
/// inherited signature carries a native type is fixed by making its containing type internal.
/// </para>
/// <para>
/// The rule runs only when the build's binary categories file (<see cref="BinaryCategories"/>) gives the compiling
/// assembly the <c>production</c> category; test and analyzer assemblies, and a compilation given no categories file,
/// are not checked. Native structs are recognized where they are declared, from source: an assembly can expose another
/// assembly's struct only when that struct is itself public, and its own assembly reports it there.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoPublicNativeTypesAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0108";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A production assembly must not make a native type public",
        messageFormat: "'{0}' makes the native type '{1}' public; native types stay internal to their assembly",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "No public type, and no public member's signature, in a production assembly may be or carry a native type: nint, nuint, a pointer, a function pointer, a native struct, a native callback delegate, or a COM interface, including inside a generic argument or an array. Native types stay internal; the public surface uses managed types.");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => SupportedRules;

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(startContext =>
        {
            BinaryCategories categories = BinaryCategories.Read(startContext.Options, startContext.CancellationToken);
            if (categories.CategoryOf(startContext.Compilation) != BinaryCategory.Production)
            {
                return;
            }

            startContext.RegisterSymbolAction(
                AnalyzeSymbol,
                SymbolKind.NamedType,
                SymbolKind.Field,
                SymbolKind.Property,
                SymbolKind.Event,
                SymbolKind.Method);
        });
    }

    private static void AnalyzeSymbol(SymbolAnalysisContext context)
    {
        ISymbol symbol = context.Symbol;
        if (symbol.IsImplicitlyDeclared || !IsPublic(symbol) || symbol.Locations.FirstOrDefault(location => location.IsInSource) is not { } location)
        {
            return;
        }

        foreach (ITypeSymbol carried in CarriedTypes(symbol).Where(NativeTypes.Contains))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, symbol.ToDisplayString(), TypeTree.Describe(carried)));
        }
    }

    // The types a public symbol puts on the public surface.
    private static IEnumerable<ITypeSymbol> CarriedTypes(ISymbol symbol)
    {
        switch (symbol)
        {
            case INamedTypeSymbol type:
                if (NativeTypes.IsNativeDeclaration(type))
                {
                    yield return type;
                }

                if (type.TypeKind == TypeKind.Delegate && type.DelegateInvokeMethod is { } invoke)
                {
                    yield return invoke.ReturnType;
                    foreach (IParameterSymbol parameter in invoke.Parameters)
                    {
                        yield return parameter.Type;
                    }
                }

                if (type.BaseType is { } baseType)
                {
                    yield return baseType;
                }

                foreach (INamedTypeSymbol implemented in type.Interfaces)
                {
                    yield return implemented;
                }

                break;
            case IFieldSymbol field:
                yield return field.Type;
                break;
            case IPropertySymbol property:
                yield return property.Type;
                foreach (IParameterSymbol parameter in property.Parameters)
                {
                    yield return parameter.Type;
                }

                break;
            case IEventSymbol @event:
                yield return @event.Type;
                break;
            case IMethodSymbol method when method.MethodKind is not (MethodKind.PropertyGet or MethodKind.PropertySet
                or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise or MethodKind.DelegateInvoke
                or MethodKind.LocalFunction or MethodKind.AnonymousFunction):
                yield return method.ReturnType;
                foreach (IParameterSymbol parameter in method.Parameters)
                {
                    yield return parameter.Type;
                }

                break;
        }
    }

    // Visible to another assembly: the symbol and every containing type are public, protected or protected internal.
    private static bool IsPublic(ISymbol symbol)
    {
        for (ISymbol? current = symbol; current is not null and not INamespaceSymbol; current = current.ContainingSymbol)
        {
            if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The one reading of what a native type is, for <see cref="NoPublicNativeTypesAnalyzer"/>.
    /// </summary>
    private static class NativeTypes
    {
        /// <summary>Gets a value indicating whether a type is native or reaches a native type through a generic
        /// argument, an array element or a pointer target.</summary>
        internal static bool Contains(ITypeSymbol type) => Contains(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

        /// <summary>Gets a value indicating whether a declared named type is itself native: a native struct, a native
        /// callback delegate or a COM interface.</summary>
        internal static bool IsNativeDeclaration(INamedTypeSymbol type) =>
            IsNativeDeclaration(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

        private static bool Contains(ITypeSymbol type, HashSet<ITypeSymbol> visited)
        {
            if (!visited.Add(type))
            {
                return false;
            }

            return type switch
            {
                IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
                IArrayTypeSymbol array => Contains(array.ElementType, visited),
                INamedTypeSymbol named => named.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr
                    || IsNativeDeclaration(named, visited)
                    || named.TypeArguments.Any(argument => Contains(argument, visited)),
                _ => false,
            };
        }

        private static bool IsNativeDeclaration(INamedTypeSymbol type, HashSet<ITypeSymbol> visited)
        {
            INamedTypeSymbol definition = type.OriginalDefinition;
            return definition.TypeKind switch
            {
                TypeKind.Struct => HasNativeLayout(definition) || definition.GetMembers().OfType<IFieldSymbol>()
                    .Any(field => !field.IsStatic && Contains(field.Type, visited)),
                TypeKind.Delegate => Has(definition, KnownNamespaces.SystemRuntimeInteropServices, "UnmanagedFunctionPointerAttribute")
                    || (definition.DelegateInvokeMethod is { } invoke
                        && (Contains(invoke.ReturnType, visited) || invoke.Parameters.Any(parameter => Contains(parameter.Type, visited)))),
                TypeKind.Interface => Has(definition, KnownNamespaces.SystemRuntimeInteropServices, "ComImportAttribute")
                    || Has(definition, KnownNamespaces.SystemRuntimeInteropServicesMarshalling, "GeneratedComInterfaceAttribute"),
                _ => false,
            };
        }

        // [StructLayout(LayoutKind.Sequential)] or [StructLayout(LayoutKind.Explicit)]; LayoutKind.Auto is managed.
        private static bool HasNativeLayout(INamedTypeSymbol type) =>
            type.GetAttributes().Any(attribute => WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "StructLayoutAttribute")
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is { } kind
                && Convert.ToInt32(kind, CultureInfo.InvariantCulture) != (int)LayoutKind.Auto);

        private static bool Has(INamedTypeSymbol type, string containingNamespace, string name) =>
            type.GetAttributes().Any(attribute => WellKnownType.Is(attribute.AttributeClass, containingNamespace, name));
    }
}
