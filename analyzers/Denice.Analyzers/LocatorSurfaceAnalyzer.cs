// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// DN0120 — the service locator keeps Landorphan's <c>IocServiceLocator</c> shape (<see cref="LocatorSurface"/>), so nothing
/// reaches a service except through <c>IServiceLookup</c>, directly or through a static <c>ServiceLookup</c> forward:
/// <list type="bullet">
/// <item>In <c>Denice.Composition</c>: every visible type and member is on the fixed public surface; its
/// <c>InternalsVisibleTo</c> names only Denice.Tests and Denice.TestHelpers; each public static method of
/// <c>ServiceLookup</c> is a one-line forward through the interface member <see cref="LocatorSurface.Forwards"/> pairs it
/// with (<c>Get</c> to <c>IServiceLookup.Resolve</c>, <c>All</c> to <c>ResolveAll</c>, <c>Start</c> to
/// <c>IServiceLookupManager.Start</c>, <c>Run</c> to <c>IServiceLookupManager.Run</c>), and
/// <c>ServiceLookup.Instance</c> hands the locator out as <c>IServiceLookup</c>; the locator's implementation is not public,
/// is sealed, and has no member a caller can use but its explicit interface implementations (and the constructor only
/// <c>ServiceLookup</c> calls).</item>
/// <item>In every assembly: no field, property, event, method or parameter has the implementation in its type; only
/// <c>ServiceLookup</c> makes one, and only once, so there is no second factory; and no code casts or type-tests a
/// locator interface to reach past it.</item>
/// <item>Outside <c>Denice.Composition</c>, as Landorphan's tests reach an isolated container only through
/// <c>IocContainer.TestHookCreateIsolatedContainer</c>: no code makes a <c>Layer</c> (the locator makes them, and its own
/// tests get isolated ones from <c>Layer.TestHookCreateIsolatedLayer</c>); and only the locator's own tests (Denice.Tests'
/// Composition folder) use a test hook or make any other internal type of the lookup.</item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LocatorSurfaceAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The diagnostic identifier reported by this analyzer.</summary>
    public const string DiagnosticId = "DN0120";

    /// <summary>Why a visible type or member is reported: it is not on the fixed surface.</summary>
    internal const string NotOnSurface = "is not on Denice.Composition's fixed public surface";

    /// <summary>Why an <c>InternalsVisibleTo</c> grant is reported.</summary>
    internal const string ForbiddenGrant = "is granted Denice.Composition's internals; only Denice.Tests and Denice.TestHelpers may be";

    /// <summary>Why a <c>ServiceLookup</c> static method is reported: it is not a one-line forward.</summary>
    internal const string NotAForward = "is not a one-line forward through the IServiceLookup or IServiceLookupManager member it forwards to (Get to Resolve, All to ResolveAll, Start to Start, Run to Run)";

    /// <summary>Why <c>ServiceLookup.Instance</c> is reported: it hands the locator out as another type.</summary>
    internal const string InstanceNotTheInterface = "must hand out the locator as IServiceLookup";

    /// <summary>Why the implementation itself is reported: it is public or not sealed.</summary>
    internal const string ImplementationExposed = "implements the locator, so it must be sealed and not public";

    /// <summary>Why a member of the implementation is reported: a caller could use it.</summary>
    internal const string ImplementationMemberExposed = "is a member of the locator's implementation a caller can use; implement an interface member explicitly instead";

    /// <summary>Why a member is reported: its type carries the implementation.</summary>
    internal const string CarriesImplementation = "has the locator's implementation in its type; hold the locator only as IServiceLookup";

    /// <summary>Why an object creation is reported: only ServiceLookup makes the locator.</summary>
    internal const string MadeOutsideServiceLookup = "makes the locator outside ServiceLookup; get it from ServiceLookup.Instance";

    /// <summary>Why a second creation of the implementation is reported: it is a second factory.</summary>
    internal const string SecondFactory = "makes the locator a second time; ServiceLookup makes the one locator once";

    /// <summary>Why making a layer outside the lookup is reported.</summary>
    internal const string LayerMadeOutside = "makes a layer outside the locator; the locator's own tests get an isolated one from Layer.TestHookCreateIsolatedLayer";

    /// <summary>Why using a test hook, or making another internal type, outside the locator's own tests is reported.</summary>
    internal const string OnlyInLocatorTests = "is the lookup's internals, for the locator's own tests (Denice.Tests' Composition folder) only";

    /// <summary>Why a cast or type test is reported: it reaches past a locator interface.</summary>
    internal const string ReachesPastInterface = "reaches past a locator interface to another type; use the interface as it is";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "The service locator is reached only through IServiceLookup",
        messageFormat: "'{0}' {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The service locator follows Landorphan's IocServiceLocator: a sealed, non-public implementation of IServiceLookup (lookup) and IServiceLookupManager (management) whose members are explicit interface implementations, handed out only by ServiceLookup.Instance as IServiceLookup, with ServiceLookup.Get/All/Start as one-line forwards to IServiceLookup.Resolve/ResolveAll and IServiceLookupManager.Start. Denice.Composition's public surface is fixed (Registrar, Resolver, ServiceLookup's forwards and Instance, the two interfaces, ServiceRegistrationException, AllocationFreeAttribute) and its internals go only to Denice.Tests and Denice.TestHelpers. In every assembly, no member's type carries the implementation, only ServiceLookup makes it, once, and no code casts or type-tests a locator interface to another type. Outside Denice.Composition no code makes a Layer, and only the locator's own tests (Denice.Tests' Composition folder) use a test hook such as Layer.TestHookCreateIsolatedLayer or make another internal type of the lookup.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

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
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        bool isLookup = string.Equals(context.Compilation.AssemblyName, ServiceType.LookupAssemblyName, StringComparison.Ordinal);
        var creations = new ConcurrentBag<Location>();
        if (isLookup)
        {
            context.RegisterCompilationEndAction(InspectGrants);
            context.RegisterCompilationEndAction(end => ReportSecondFactories(end, creations));
            context.RegisterSymbolAction(InspectSurface, SymbolKind.NamedType, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field, SymbolKind.Event);
            context.RegisterOperationAction(InspectForward, OperationKind.MethodBody);
        }

        context.RegisterSymbolAction(InspectCarrier, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field, SymbolKind.Event);
        context.RegisterOperationAction(operation => InspectCreation(operation, isLookup, creations), OperationKind.ObjectCreation);
        context.RegisterOperationAction(InspectTestHook, OperationKind.Invocation, OperationKind.MethodReference);
        context.RegisterOperationAction(InspectReachPast, OperationKind.Conversion, OperationKind.IsType, OperationKind.DeclarationPattern, OperationKind.TypePattern);
    }

    // Denice.Composition's InternalsVisibleTo grants: only the tests and the test helpers.
    private static void InspectGrants(CompilationAnalysisContext context)
    {
        foreach (AttributeData attribute in context.Compilation.Assembly.GetAttributes())
        {
            if (WellKnownType.Is(attribute.AttributeClass, "System.Runtime.CompilerServices", "InternalsVisibleToAttribute")
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is string grantee
                && !LocatorSurface.InternalsGrantees.Contains(grantee.Split(',')[0].Trim()))
            {
                context.ReportDiagnostic(Diagnostic.Create(Rule, Location.None, grantee, ForbiddenGrant));
            }
        }
    }

    // Denice.Composition's types and members: the fixed public surface, ServiceLookup.Instance's type, and the
    // implementation's shape.
    private static void InspectSurface(SymbolAnalysisContext context)
    {
        ISymbol symbol = context.Symbol;
        if (symbol is IMethodSymbol { AssociatedSymbol: not null })
        {
            return;
        }

        if (LocatorSurface.IsVisibleOutside(symbol)
            && !LocatorSurface.PublicSurface.Contains(symbol.GetDocumentationCommentId() ?? string.Empty))
        {
            Report(context, symbol, NotOnSurface);
        }

        if (symbol is IPropertySymbol { IsStatic: true } property
            && string.Equals(property.Name, LocatorSurface.InstancePropertyName, StringComparison.Ordinal)
            && LocatorSurface.IsLookupType(property.ContainingType, LocatorSurface.ForwardsTypeName)
            && !LocatorSurface.IsLookupType(property.Type as INamedTypeSymbol, LocatorSurface.LookupInterfaceName))
        {
            Report(context, symbol, InstanceNotTheInterface);
        }

        if (symbol is INamedTypeSymbol type && LocatorSurface.IsImplementation(type)
            && (!type.IsSealed || LocatorSurface.IsVisibleOutside(type)))
        {
            Report(context, symbol, ImplementationExposed);
        }

        if (symbol.ContainingType is { } owner && LocatorSurface.IsImplementation(owner) && IsUsableByACaller(symbol))
        {
            Report(context, symbol, ImplementationMemberExposed);
        }
    }

    // A member of the implementation a caller could use: anything not private, except its constructor (DN0120 lets only
    // ServiceLookup call it) and what the compiler declares.
    private static bool IsUsableByACaller(ISymbol member) =>
        !member.IsImplicitlyDeclared
        && member.DeclaredAccessibility != Accessibility.Private
        && member is not IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor };

    // Each public static method of ServiceLookup: one statement, an invocation of the interface member it forwards to.
    private static void InspectForward(OperationAnalysisContext context)
    {
        if (context.ContainingSymbol is not IMethodSymbol { IsStatic: true, MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Public } method
            || !LocatorSurface.IsLookupType(method.ContainingType, LocatorSurface.ForwardsTypeName))
        {
            return;
        }

        var body = (IMethodBodyOperation)context.Operation;
        if (!LocatorSurface.Forwards.TryGetValue(method.Name, out string? target)
            || !IsForward(body.ExpressionBody ?? body.BlockBody, target))
        {
            Report(context, method, NotAForward);
        }
    }

    private static bool IsForward(IBlockOperation? body, string name)
    {
        IOperation? only = body is { Operations.Length: 1 } ? body.Operations[0] : null;
        IOperation? value = only switch
        {
            IReturnOperation returned => returned.ReturnedValue,
            IExpressionStatementOperation statement => statement.Operation,
            _ => null,
        };

        while (value is IConversionOperation { IsImplicit: true } conversion)
        {
            value = conversion.Operand;
        }

        return value is IInvocationOperation invocation
            && string.Equals(invocation.TargetMethod.Name, name, StringComparison.Ordinal)
            && (LocatorSurface.IsLookupType(invocation.TargetMethod.ContainingType, LocatorSurface.LookupInterfaceName)
                || LocatorSurface.IsLookupType(invocation.TargetMethod.ContainingType, LocatorSurface.ManagerInterfaceName));
    }

    // Any member whose type carries the implementation: a field, property, event, method return or parameter.
    private static void InspectCarrier(SymbolAnalysisContext context)
    {
        ISymbol symbol = context.Symbol;
        if (symbol.IsImplicitlyDeclared || symbol is IMethodSymbol { AssociatedSymbol: not null })
        {
            return;
        }

        ImmutableArray<ITypeSymbol> types = symbol switch
        {
            IFieldSymbol field => [field.Type],
            IPropertySymbol property => [property.Type, .. property.Parameters.Select(parameter => parameter.Type)],
            IEventSymbol @event => [@event.Type],
            IMethodSymbol method => [method.ReturnType, .. method.Parameters.Select(parameter => parameter.Type)],
            _ => [],
        };

        if (types.Any(type => TypeTree.Any(type, LocatorSurface.IsImplementation)))
        {
            Report(context, symbol, CarriesImplementation);
        }
    }

    // Making the implementation anywhere but ServiceLookup, where each creation is counted for the second-factory check,
    // and, outside the lookup, making a layer, or another internal type outside the locator's own tests.
    private static void InspectCreation(OperationAnalysisContext context, bool isLookup, ConcurrentBag<Location> creations)
    {
        if (context.Operation.Type is not INamedTypeSymbol made)
        {
            return;
        }

        string? why = null;
        if (LocatorSurface.IsImplementation(made))
        {
            if (LocatorSurface.IsLookupType(context.ContainingSymbol.ContainingType, LocatorSurface.ForwardsTypeName))
            {
                creations.Add(context.Operation.Syntax.GetLocation());
            }
            else
            {
                why = MadeOutsideServiceLookup;
            }
        }
        else if (!isLookup && LocatorSurface.IsLookupType(made, LocatorSurface.LayerTypeName))
        {
            why = LayerMadeOutside;
        }
        else if (!isLookup && LocatorSurface.IsLookupInternal(made)
            && !LocatorSurface.IsLocatorTest(context.Compilation, context.Operation.Syntax.SyntaxTree.FilePath))
        {
            why = OnlyInLocatorTests;
        }

        if (why is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), made.Name, why));
        }
    }

    // The one locator is made once: every creation past the first is a second factory, and all of them are reported.
    private static void ReportSecondFactories(CompilationAnalysisContext context, ConcurrentBag<Location> creations)
    {
        if (creations.Count < 2)
        {
            return;
        }

        foreach (Location location in creations)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, "new", SecondFactory));
        }
    }

    // A test hook of the lookup, called or captured, anywhere but the locator's own tests.
    private static void InspectTestHook(OperationAnalysisContext context)
    {
        IMethodSymbol? method = context.Operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IMethodReferenceOperation reference => reference.Method,
            _ => null,
        };

        if (method is not null
            && method.Name.StartsWith(LocatorSurface.TestHookPrefix, StringComparison.Ordinal)
            && string.Equals(method.ContainingAssembly?.Name, ServiceType.LookupAssemblyName, StringComparison.Ordinal)
            && !LocatorSurface.IsLocatorTest(context.Compilation, context.Operation.Syntax.SyntaxTree.FilePath))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Rule, context.Operation.Syntax.GetLocation(), method.ContainingType.Name + "." + method.Name, OnlyInLocatorTests));
        }
    }

    // A cast, 'as', 'is' or type pattern that takes a locator interface to another type.
    private static void InspectReachPast(OperationAnalysisContext context)
    {
        (ITypeSymbol? from, ITypeSymbol? to) = context.Operation switch
        {
            IConversionOperation { IsImplicit: false } conversion => (conversion.Operand.Type, conversion.Type),
            IIsTypeOperation test => (test.ValueOperand.Type, test.TypeOperand),
            IDeclarationPatternOperation declaration => (declaration.InputType, declaration.MatchedType),
            ITypePatternOperation pattern => (pattern.InputType, pattern.MatchedType),
            _ => (null, null),
        };

        if (LocatorSurface.IsLocatorInterface(from) && !SymbolEqualityComparer.Default.Equals(from, to))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Rule, context.Operation.Syntax.GetLocation(), from!.ToDisplayString(), ReachesPastInterface));
        }
    }

    private static void Report(SymbolAnalysisContext context, ISymbol symbol, string why) =>
        context.ReportDiagnostic(Diagnostic.Create(Rule, symbol.Locations.FirstOrDefault() ?? Location.None, symbol.ToDisplayString(), why));

    private static void Report(OperationAnalysisContext context, ISymbol symbol, string why) =>
        context.ReportDiagnostic(Diagnostic.Create(Rule, symbol.Locations.FirstOrDefault() ?? Location.None, symbol.ToDisplayString(), why));
}
