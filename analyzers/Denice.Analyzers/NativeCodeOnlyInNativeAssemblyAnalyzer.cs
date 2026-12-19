// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0116 (Tim: "no native code in any production assembly unless it is a .Native assembly. No exceptions."): reports every
/// piece of native code in a production assembly that is not a <c>*.Native</c> assembly. Native code is any of:
/// <list type="bullet">
/// <item>a native use, as the one shared recognizer <see cref="NativeInteropUse"/> reads it: a P/Invoke declaration or
/// call, a <c>Marshal</c> member, a <c>NativeLibrary</c> member, a function-pointer call, the address of an
/// <c>[UnmanagedCallersOnly]</c> method, and a <c>ComWrappers</c> creation;</item>
/// <item>unsafe code, as <see cref="UnsafeSyntax"/> reads it; and</item>
/// <item>a native type, as <see cref="NativeTypes"/> reads it (nint, nuint, a pointer, a function pointer, a native struct, a
/// native callback delegate or a COM interface, also inside a generic argument or array), in any field, property, event,
/// parameter or return type, interface members included.</item>
/// </list>
/// The rule runs only when the build's binary categories file (<see cref="BinaryCategories"/>) gives the compiling assembly
/// the <c>production</c> category; test and analyzer assemblies, and a compilation given no categories file, are not
/// checked. Generated code is analyzed only so a <c>[LibraryImport]</c> declaration, whose partial method the generator
/// marks as generated, is seen; every other generated piece is skipped.
/// <para>
/// It is a warning, so it fails the build (warnings are errors); the native code it found moved into the <c>*.Native</c>
/// assemblies, and every row of the native owner table names an owner in one.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NativeCodeOnlyInNativeAssemblyAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0116";

    private const string Category = "Denice.Architecture";

    private const string UnsafeCode = "unsafe code";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Native code must live only in a *.Native assembly",
        messageFormat: "'{0}' is native code ({1}) in {2}, which is not a *.Native assembly; move it into a *.Native assembly behind an interface",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "No production assembly other than a *.Native assembly may hold native code: a P/Invoke declaration or call, a Marshal or NativeLibrary member, a function-pointer call, the address of an [UnmanagedCallersOnly] method, a ComWrappers creation, unsafe code, or a native type (nint, nuint, a pointer, a function pointer, a native struct, a native callback delegate or a COM interface) in any field, property, event, parameter or return type. The native code moves into the OS's *.Native assembly behind an interface its callers already use.");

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

        // Generated code is analyzed only so a [LibraryImport] declaration is seen (see DN0101); every callback skips
        // generated code itself.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        string? assemblyName = context.Compilation.AssemblyName;
        BinaryCategories categories = BinaryCategories.Read(context.Options, context.CancellationToken);
        if (CrossPlatformBoundary.IsNativeAssembly(assemblyName) || categories.CategoryOf(context.Compilation) != BinaryCategory.Production)
        {
            return;
        }

        MemberUseScanner.Register(context, InspectMemberUse);
        context.RegisterOperationAction(InspectFunctionPointerInvocation, OperationKind.FunctionPointerInvocation);
        context.RegisterSyntaxNodeAction(InspectUnsafeConstruct, UnsafeSyntax.Constructs);
        context.RegisterSyntaxNodeAction(InspectUnsafeModifier, UnsafeSyntax.ModifiedDeclarations);
        context.RegisterSymbolAction(
            InspectMemberTypes,
            SymbolKind.NamedType,
            SymbolKind.Field,
            SymbolKind.Property,
            SymbolKind.Event,
            SymbolKind.Method);
    }

    private static void InspectMemberUse(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        NativeUseShape shape = NativeInteropUse.Classify(context.Operation, member, type);
        if (context.IsGeneratedCode || shape == NativeUseShape.None)
        {
            return;
        }

        Report(context.ReportDiagnostic, context.Operation.Syntax.GetLocation(), MemberUseScanner.Describe(member, type), Describe(shape), context.Compilation);
    }

    private static void InspectFunctionPointerInvocation(OperationAnalysisContext context)
    {
        if (!context.IsGeneratedCode)
        {
            Report(
                context.ReportDiagnostic,
                context.Operation.Syntax.GetLocation(),
                context.Operation.Syntax.ToString(),
                Describe(NativeUseShape.FunctionPointerInvocation),
                context.Compilation);
        }
    }

    private static void InspectUnsafeConstruct(SyntaxNodeAnalysisContext context)
    {
        if (!context.IsGeneratedCode)
        {
            Report(context.ReportDiagnostic, context.Node.GetLocation(), context.Node.Kind().ToString(), UnsafeCode, context.Compilation);
        }
    }

    private static void InspectUnsafeModifier(SyntaxNodeAnalysisContext context)
    {
        Location location = UnsafeSyntax.UnsafeModifier(context.Node);
        if (!context.IsGeneratedCode && location != Location.None)
        {
            Report(context.ReportDiagnostic, location, SyntaxKind.UnsafeKeyword.ToString(), UnsafeCode, context.Compilation);
        }
    }

    // A P/Invoke declaration, and every native type a member's signature carries.
    private static void InspectMemberTypes(SymbolAnalysisContext context)
    {
        ISymbol symbol = context.Symbol;
        bool pInvoke = symbol is IMethodSymbol method && PInvoke.IsPInvoke(method);
        if (symbol.IsImplicitlyDeclared
            || (context.IsGeneratedCode && !pInvoke)
            || symbol.Locations.FirstOrDefault(location => location.IsInSource) is not { } location)
        {
            return;
        }

        string name = symbol.ToDisplayString();
        if (pInvoke)
        {
            Report(context.ReportDiagnostic, location, name, Describe(NativeUseShape.PInvoke), context.Compilation);
        }

        foreach (ITypeSymbol carried in SignatureTypes(symbol).Where(NativeTypes.Contains).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default))
        {
            Report(context.ReportDiagnostic, location, name, "the native type '" + TypeTree.Describe(carried) + "'", context.Compilation);
        }
    }

    // The types a member's signature carries; a delegate's are its Invoke's. A property's and an event's accessors are read
    // through their property and event, so they are not read again.
    private static IEnumerable<ITypeSymbol> SignatureTypes(ISymbol symbol)
    {
        switch (symbol)
        {
            case INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke }:
                yield return invoke.ReturnType;
                foreach (IParameterSymbol parameter in invoke.Parameters)
                {
                    yield return parameter.Type;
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
                or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise):
                yield return method.ReturnType;
                foreach (IParameterSymbol parameter in method.Parameters)
                {
                    yield return parameter.Type;
                }

                break;
        }
    }

    private static string Describe(NativeUseShape shape) => shape switch
    {
        NativeUseShape.PInvoke => "a P/Invoke",
        NativeUseShape.Marshal => "a Marshal use",
        NativeUseShape.NativeLibrary => "a NativeLibrary use",
        NativeUseShape.FunctionPointerInvocation => "a function-pointer call",
        NativeUseShape.UnmanagedCallersOnlyAddress => "the address of an [UnmanagedCallersOnly] method",
        _ => "a ComWrappers creation",
    };

    private static void Report(Action<Diagnostic> report, Location location, string subject, string kind, Compilation compilation) =>
        report(Diagnostic.Create(Rule, location, subject, kind, compilation.AssemblyName));
}
