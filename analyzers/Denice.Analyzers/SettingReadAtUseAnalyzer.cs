// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// setting-read-at-use (DN0046), approved with settings-guards (Tim, 2026-12-09: "Yes on these two.."). The spec's words:
/// "setting-read-at-use: ISettings.Get results are never stored in a field or property. Exact types, one failing and one
/// passing test, no exemptions; a new or wider rule needs Tim." The value returned by <c>Denice.Abstractions.Contracts.ISettings.Read&lt;T&gt;</c> (the reader's
/// <c>Get</c> in the approved text), or by a method that implements it, is reported when it goes straight into a field or
/// property, instance or static: an assignment or <c>??=</c> to one, a field or property initializer, or an argument to a
/// primary-constructor parameter the compiler keeps in a hidden field (a captured parameter) or in a record's positional
/// property. The value is followed through conversions and the branches of <c>?:</c>, <c>??</c> and a switch expression,
/// which hand it on unchanged. A local is allowed: code reads the setting where it uses it, so a change reaches the next
/// read. Every assembly is analysed.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SettingReadAtUseAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0046";

    private const string Category = "Denice.Architecture";

    private const string SettingsAssemblyName = "Denice.Abstractions";

    private const string SettingsTypeName = "ISettings";

    private const string ReadMethodName = "Read";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Never store a setting's value: read it where it is used",
        messageFormat: "'{0}' stores the value of ISettings.Read; read the setting where it is used and hold it only in a local",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The value returned by Denice.Abstractions.Contracts.ISettings.Read<T> must not be stored in a field or property, instance or static: not assigned to one, not a field or property initializer, and not passed to a primary-constructor parameter that is captured or becomes a record's positional property. Code reads the setting with ServiceLookup.Get<ISettings>().Read(...) where it uses it and holds the value only in a local, so a changed setting reaches the next read.");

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
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!IsSettingsRead(invocation.TargetMethod) || StoredIn(invocation) is not { } store)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.Syntax.GetLocation(), store.Name));
    }

    // ISettings.Read itself, or the method a class implementing ISettings answers it with.
    private static bool IsSettingsRead(IMethodSymbol method)
    {
        IMethodSymbol read = method.OriginalDefinition;
        if (!string.Equals(read.Name, ReadMethodName, StringComparison.Ordinal) && read.MethodKind != MethodKind.ExplicitInterfaceImplementation)
        {
            return false;
        }

        if (IsSettingsInterface(read.ContainingType))
        {
            return true;
        }

        return read.ContainingType.AllInterfaces
            .Where(IsSettingsInterface)
            .SelectMany(settings => settings.GetMembers(ReadMethodName))
            .Any(member => SymbolEqualityComparer.Default.Equals(read.ContainingType.FindImplementationForInterfaceMember(member), read));
    }

    private static bool IsSettingsInterface(INamedTypeSymbol? type) =>
        WellKnownType.IsInAssembly(type, KnownNamespaces.DeniceAbstractionsContracts, SettingsTypeName, SettingsAssemblyName);

    // The field, property or captured parameter the read value goes straight into, or null when it goes anywhere else.
    private static ISymbol? StoredIn(IOperation read)
    {
        IOperation value = PassedOn(read);
        return value.Parent switch
        {
            ISimpleAssignmentOperation assignment when assignment.Value == value => Member(assignment.Target),
            ICoalesceAssignmentOperation assignment when assignment.Value == value => Member(assignment.Target),
            IFieldInitializerOperation initializer => initializer.InitializedFields.FirstOrDefault(),
            IPropertyInitializerOperation initializer => initializer.InitializedProperties.FirstOrDefault(),
            IArgumentOperation { Parameter: { } parameter } when KeptByPrimaryConstructor(parameter) => parameter,
            _ => null,
        };
    }

    // Climbs through the operations that hand the value on unchanged: a conversion, a branch of ?:, ?? or a switch expression.
    private static IOperation PassedOn(IOperation value)
    {
        while (value.Parent is { } parent && HandsOn(parent, value))
        {
            value = parent is ISwitchExpressionArmOperation ? parent.Parent ?? parent : parent;
        }

        return value;
    }

    private static bool HandsOn(IOperation parent, IOperation value) => parent switch
    {
        IConversionOperation => true,
        IConditionalOperation conditional => conditional.WhenTrue == value || conditional.WhenFalse == value,
        ICoalesceOperation coalesce => coalesce.Value == value || coalesce.WhenNull == value,
        ISwitchExpressionArmOperation arm => arm.Value == value && arm.Parent is not null,
        _ => false,
    };

    private static ISymbol? Member(IOperation target) => target switch
    {
        IFieldReferenceOperation field => field.Field,
        IPropertyReferenceOperation { Property.IsIndexer: false } property => property.Property,
        _ => null,
    };

    // A primary-constructor parameter the compiler stores: captured into its hidden "<name>P" field, or a record's
    // positional parameter, which becomes a property of the same name.
    private static bool KeptByPrimaryConstructor(IParameterSymbol parameter)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
            || !constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is TypeDeclarationSyntax))
        {
            return false;
        }

        INamedTypeSymbol type = constructor.ContainingType;
        string hiddenField = "<" + parameter.Name + ">P";
        return type.GetMembers(hiddenField).Any(member => member is IFieldSymbol { IsImplicitlyDeclared: true })
            || (type.IsRecord && type.GetMembers(parameter.Name).Any(member => member is IPropertySymbol));
    }
}
