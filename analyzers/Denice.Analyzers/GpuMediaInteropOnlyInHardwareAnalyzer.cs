// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// DN0104 (Option A, Tim: "the new assemblies and rules like the pattern of this codebase demonstrates"): an operating
/// system's GPU, graphics and video-encode native code may be declared or called only in that OS's
/// <c>Denice.CrossPlatform.&lt;OS&gt;.Native</c> assembly, where thin owned adapters (its owner classes per the native owner
/// table, DN0101) hand it out behind interfaces. The per-OS assembly keeps the logic and reaches the hardware only through
/// those interfaces, so the logic is unit-tested with fakes on every machine. Reported outside the native assembly:
/// <list type="bullet">
/// <item>a <c>[DllImport]</c>/<c>[LibraryImport]</c> declaration naming one of the OS's GPU/media libraries;</item>
/// <item>a call to such a P/Invoke (including the native assembly's own, reached through a friend grant);</item>
/// <item>a <c>NativeLibrary.Load</c>/<c>TryLoad</c> of one of those libraries, and a <c>NativeLibrary.GetExport</c>/
/// <c>TryGetExport</c> on the handle such a load returned;</item>
/// <item>a written use of one of the OS's managed GPU types (SkiaSharp <c>GR*</c>; on Windows the Vortice Direct3D11, DXGI
/// and Media Foundation types), and any instance member use of one, within that OS's build;</item>
/// <item>a call to one of the OS's export resolvers (on Linux, <c>NativeLibrary.GetExport</c> function pointers).</item>
/// </list>
/// Each OS is a <see cref="HardwareInteropProfile"/>; only enforced profiles are checked (macOS, Windows and Linux are all
/// enforced). Within the native assembly, the native owner table (DN0101) confines each library to its owner class.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GpuMediaInteropOnlyInHardwareAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0104";

    private const string Category = "Denice.Architecture";
    private const string NativeLibraryTypeName = "NativeLibrary";
    private const string LoadMethodName = "Load";
    private const string TryLoadMethodName = "TryLoad";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "GPU and media native code must live only in the OS's native assembly",
        messageFormat: "GPU/media native code '{0}' is outside {1}; it lives only in that native assembly, in its owner classes, behind their interfaces",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A P/Invoke declaration or call naming one of an operating system's GPU, graphics or video-encode native libraries (macOS: Metal, QuartzCore, IOSurface, CoreVideo, AVFoundation; Windows: ANGLE's av_libglesv2), a NativeLibrary.Load/TryLoad of one of them or a GetExport/TryGetExport on the handle it returned, a use of that OS's managed GPU types (SkiaSharp GR*; on Windows also the Vortice Direct3D11, DXGI and MediaFoundation types), or a call to its export resolvers is allowed only in that OS's Denice.CrossPlatform.<OS>.Native assembly, and there only in its owner classes per the native owner table (DN0101). The adapters there are internal sealed with private constructors and are handed out only as their interfaces; the per-OS assembly keeps the logic and reaches the hardware through those interfaces.");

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

        // Analyze (but do not report in) generated code, exactly as DN0008: a [LibraryImport] partial's attribute is
        // visited only when generated code is analyzed, while the generator's own stubs never report.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        Compilation compilation = context.Compilation;
        ImmutableArray<HardwareInteropProfile> guarding = HardwareInteropProfile.All
            .Where(profile => profile.IsEnforced && !profile.IsHardwareAssembly(compilation))
            .ToImmutableArray();
        if (guarding.IsEmpty)
        {
            return;
        }

        // The native libraries are OS-specific names, so they are banned in every compilation but the native assembly.
        // The managed GPU types and resolvers are shared across OSes, so they are banned only within the OS's own build.
        ImmutableArray<HardwareInteropProfile> builtFor = guarding.Where(profile => profile.IsBuiltFor(compilation)).ToImmutableArray();
        context.RegisterSyntaxNodeAction(node => AnalyzeImport(node, guarding), SyntaxKind.Attribute);
        MemberUseScanner.Register(context, (operation, member, type) => AnalyzeMemberUse(operation, member, type, guarding, builtFor));
        if (!builtFor.IsEmpty)
        {
            WrittenNameScanner.Register(context, (node, symbol) => AnalyzeWrittenName(node, symbol, builtFor));
        }
    }

    private static void AnalyzeImport(SyntaxNodeAnalysisContext context, ImmutableArray<HardwareInteropProfile> guarding)
    {
        var attribute = (AttributeSyntax)context.Node;
        if (attribute.ArgumentList is not { Arguments.Count: > 0 } arguments
            || !AttributeIdentity.IsAnyOf(context.SemanticModel, attribute, PInvoke.InteropAttributes, context.CancellationToken)
            || context.SemanticModel.GetConstantValue(arguments.Arguments[0].Expression, context.CancellationToken).Value is not string library)
        {
            return;
        }

        if (OwningLibraryProfile(guarding, library) is { } profile)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, attribute.GetLocation(), library, profile.HardwareAssembly));
        }
    }

    private static void AnalyzeMemberUse(
        OperationAnalysisContext context,
        ISymbol member,
        INamedTypeSymbol type,
        ImmutableArray<HardwareInteropProfile> guarding,
        ImmutableArray<HardwareInteropProfile> builtFor)
    {
        if (member is IMethodSymbol method && PInvoke.LibraryOf(method, out _) is string library
            && OwningLibraryProfile(guarding, library) is { } native)
        {
            Report(context, member, type, native);
            return;
        }

        // A runtime load of a GPU/media library, and an export looked up on a handle such a load returned, are the same
        // native code reached without a P/Invoke declaration.
        if (DynamicallyLoadedLibrary(context.Operation, member, type) is string loaded
            && OwningLibraryProfile(guarding, loaded) is { } dynamic)
        {
            Report(context, member, type, dynamic);
            return;
        }

        foreach (HardwareInteropProfile profile in builtFor)
        {
            // Static members and constructors of a GPU type are reported at the written type name; an instance member is
            // reported here, because its receiver may carry the type without the source ever writing it.
            if ((profile.IsGpuType(type) && HasExplicitInstance(context.Operation)) || profile.IsExportResolver(member, type))
            {
                Report(context, member, type, profile);
                return;
            }
        }
    }

    private static void AnalyzeWrittenName(SyntaxNodeAnalysisContext context, ISymbol symbol, ImmutableArray<HardwareInteropProfile> builtFor)
    {
        if (symbol is not INamedTypeSymbol type)
        {
            return;
        }

        if (builtFor.FirstOrDefault(profile => profile.IsGpuType(type)) is { } owner)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, context.Node.GetLocation(), type.ToDisplayString(), owner.HardwareAssembly));
        }
    }

    // NativeLibrary.Load/TryLoad name the library in their first argument. NativeLibrary.GetExport/TryGetExport take the
    // handle a load returned: the load is traced when the handle is that call itself, or a field or local of the same file
    // initialized by it. A load anywhere else is reported where it happens.
    private static string? DynamicallyLoadedLibrary(IOperation operation, ISymbol member, INamedTypeSymbol type)
    {
        if (!WellKnownType.Is(type, KnownNamespaces.SystemRuntimeInteropServices, NativeLibraryTypeName)
            || operation is not IInvocationOperation { Arguments.Length: > 0 } invocation)
        {
            return null;
        }

        if (member.Name is LoadMethodName or TryLoadMethodName)
        {
            return invocation.Arguments[0].Value.ConstantValue.Value as string;
        }

        if (member.Name is not ("GetExport" or "TryGetExport"))
        {
            return null;
        }

        IOperation handle = Unwrap(invocation.Arguments[0].Value);
        if (handle is ILocalReferenceOperation or IFieldReferenceOperation)
        {
            handle = InitializerOf(handle) ?? handle;
        }

        return handle is IInvocationOperation { TargetMethod.Name: LoadMethodName or TryLoadMethodName, Arguments.Length: > 0 } load
            && WellKnownType.Is(load.TargetMethod.ContainingType, KnownNamespaces.SystemRuntimeInteropServices, NativeLibraryTypeName)
            ? load.Arguments[0].Value.ConstantValue.Value as string
            : null;
    }

    private static IOperation? InitializerOf(IOperation reference)
    {
        ISymbol? symbol = reference switch
        {
            ILocalReferenceOperation local => local.Local,
            IFieldReferenceOperation field => field.Field,
            _ => null,
        };
        SemanticModel? model = reference.SemanticModel;
        foreach (SyntaxReference declaration in symbol?.DeclaringSyntaxReferences ?? ImmutableArray<SyntaxReference>.Empty)
        {
            if (model is not null && declaration.SyntaxTree == model.SyntaxTree
                && declaration.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value })
            {
                return model.GetOperation(value) is { } initializer ? Unwrap(initializer) : null;
            }
        }

        return null;
    }

    private static IOperation Unwrap(IOperation operation)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    private static HardwareInteropProfile? OwningLibraryProfile(ImmutableArray<HardwareInteropProfile> profiles, string library) =>
        profiles.FirstOrDefault(profile => profile.Libraries.Contains(library));

    private static bool HasExplicitInstance(IOperation operation)
    {
        IOperation? instance = operation switch
        {
            IInvocationOperation invocation => invocation.Instance,
            IPropertyReferenceOperation property => property.Instance,
            IFieldReferenceOperation field => field.Instance,
            IMethodReferenceOperation reference => reference.Instance,
            _ => null,
        };

        // An object-initializer member (new GRMtlBackendContext { DeviceHandle = … }) has an implicit receiver; the written
        // type name of the creation already reports it.
        return instance is not null and not IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver };
    }

    private static void Report(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type, HardwareInteropProfile profile) =>
        context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), MemberUseScanner.Describe(member, type), profile.HardwareAssembly));
}
