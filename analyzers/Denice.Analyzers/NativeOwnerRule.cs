// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// The native owner table's policy (core-layering design §2): each of the six native-use shapes is legal only inside its
/// library's owner class, in that owner's assembly.
/// <list type="bullet">
/// <item>A P/Invoke declaration or call: only in the owner class <see cref="NativeOwnerTable.Resolve"/> names for its
/// library and entry point.</item>
/// <item>A <c>NativeLibrary.Load</c>/<c>TryLoad</c>: its argument must be a constant naming a library the enclosing class
/// owns, unless that class owns a row carrying <see cref="OwnerRow.LoadsPackagedLibrary"/>.</item>
/// <item>A <c>Marshal</c> member, any other <c>NativeLibrary</c> member, a function-pointer invocation, the address of an
/// <c>[UnmanagedCallersOnly]</c> method, and a <c>ComWrappers</c> creation: only inside a native owner class.</item>
/// </list>
/// Generated code is not analyzed, except that a <c>[LibraryImport]</c> declaration is checked on its method symbol (the
/// generator's attribute marks the whole partial method as generated).
/// </summary>
internal sealed class NativeOwnerRule
{
    private const string NoOwnerLabel = "no owner (give the library its row in the native owner table first)";
    private const string AnyOwnerLabel = "a native owner class";

    private readonly NativeOwnerTable table;
    private readonly DiagnosticDescriptor descriptor;

    /// <summary>Initializes a new instance of the <see cref="NativeOwnerRule"/> class.</summary>
    /// <param name="table">The native owner table.</param>
    /// <param name="descriptor">The diagnostic to report a native use outside its owner with: '{0}' is the use, '{1}' its owner.</param>
    internal NativeOwnerRule(NativeOwnerTable table, DiagnosticDescriptor descriptor)
    {
        this.table = table;
        this.descriptor = descriptor;
    }

    /// <summary>Registers the rule's actions for one compilation.</summary>
    /// <param name="context">The compilation start context.</param>
    internal void Register(CompilationStartAnalysisContext context)
    {
        MemberUseScanner.Register(context, InspectMemberUse);
        context.RegisterOperationAction(InspectFunctionPointerInvocation, OperationKind.FunctionPointerInvocation);
        context.RegisterSymbolAction(InspectDeclaration, SymbolKind.Method);
    }

    private void InspectMemberUse(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        if (context.IsGeneratedCode)
        {
            return;
        }

        NativeUseShape shape = NativeInteropUse.Classify(context.Operation, member, type);
        if (shape == NativeUseShape.None)
        {
            return;
        }

        INamedTypeSymbol? enclosingType = OwnerClass.EnclosingType(context);
        string? violation = shape switch
        {
            NativeUseShape.PInvoke => PInvokeViolation(context.Compilation, enclosingType, (IMethodSymbol)member),
            NativeUseShape.NativeLibrary when NativeInteropUse.IsLibraryLoad(context.Operation, member, out string? library) =>
                LoadViolation(context.Compilation, enclosingType, library),
            _ => AnyOwnerViolation(context.Compilation, enclosingType),
        };

        if (violation is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                descriptor, context.Operation.Syntax.GetLocation(), MemberUseScanner.Describe(member, type), violation));
        }
    }

    private void InspectFunctionPointerInvocation(OperationAnalysisContext context)
    {
        if (context.IsGeneratedCode || AnyOwnerViolation(context.Compilation, OwnerClass.EnclosingType(context)) is not { } violation)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            descriptor, context.Operation.Syntax.GetLocation(), "function-pointer call", violation));
    }

    private void InspectDeclaration(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (!PInvoke.IsPInvoke(method) || PInvokeViolation(context.Compilation, method.ContainingType, method) is not { } violation)
        {
            return;
        }

        string library = PInvoke.LibraryOf(method, out AttributeData? import) ?? string.Empty;
        Location location = import?.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
            ?? method.Locations[0];
        context.ReportDiagnostic(Diagnostic.Create(
            descriptor, location, library + "!" + PInvoke.EntryPointOf(method, import), violation));
    }

    // A P/Invoke is legal only in the owner class of its library and entry point.
    private string? PInvokeViolation(Compilation compilation, INamedTypeSymbol? enclosingType, IMethodSymbol method)
    {
        string? library = PInvoke.LibraryOf(method, out AttributeData? import);
        if (library is null || table.Resolve(library, PInvoke.EntryPointOf(method, import)) is not { } owner)
        {
            return NoOwnerLabel;
        }

        return OwnerClass.IsRowOwner(compilation, enclosingType, owner) ? null : OwnerClass.Label(owner);
    }

    // A load must name a library the enclosing class owns, as a constant; only a packaged-library loader may compute it.
    private string? LoadViolation(Compilation compilation, INamedTypeSymbol? enclosingType, string? constantLibrary)
    {
        if (constantLibrary is null)
        {
            return table.IsPackagedLibraryLoader(compilation, enclosingType)
                ? null
                : "an owner whose row loads a packaged library (any other load names its own library as a constant)";
        }

        if (table.IsOwnerOfLibrary(compilation, enclosingType, constantLibrary))
        {
            return null;
        }

        return table.Resolve(constantLibrary, string.Empty) is { } owner ? OwnerClass.Label(owner) : NoOwnerLabel;
    }

    private string? AnyOwnerViolation(Compilation compilation, INamedTypeSymbol? enclosingType) =>
        table.IsAnyOwner(compilation, enclosingType) ? null : AnyOwnerLabel;
}
