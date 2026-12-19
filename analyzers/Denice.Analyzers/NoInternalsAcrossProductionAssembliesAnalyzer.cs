// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Reports every use, in a production assembly, of a symbol that is declared in ANOTHER production assembly and is not
/// reachable there as public — its own accessibility, or that of any type containing it, is internal or private
/// protected, or protected internal used from outside a type derived from the one declaring it. Such a use compiles
/// only because the declaring assembly grants InternalsVisibleTo; the rule exists so production assemblies never use
/// each other's internals. The grant itself is not read: if the use compiled, the grant exists.
/// <para>
/// Both categories come from the build's binary categories file (<see cref="BinaryCategories"/>): the rule runs only
/// when the compiling assembly is <c>production</c>, and reports only symbols whose assembly is <c>production</c> too.
/// A test or analyzer assembly, an assembly using its own internals, and a compilation given no categories file are
/// never reported.
/// </para>
/// <para>
/// Uses are found by two lenses rather than by a syntax-name walk. The compiled operations give every member a
/// compilation actually binds — invocations (a reduced extension method read as the method it was reduced from), field,
/// property, event and method references, object creation, delegate creation, user-defined operators and conversions,
/// written casts, <c>typeof</c>, <c>sizeof</c>, <c>default(T)</c>, type tests and patterns, array creation, catch
/// clauses, written generic arguments, <c>nameof</c>, and the attribute constructors and named arguments the attribute
/// operations carry. The declarations give the types a signature carries — base classes, implemented interfaces,
/// generic constraints, field, property, indexer, event, method, local function and explicit lambda signatures, locals
/// (through <see cref="DeclaredTypeScanner"/>), and the member an override overrides. Every type is walked through
/// <see cref="TypeTree"/>, so an internal type inside a generic argument, an array element or a pointer target is
/// caught, and every symbol is reported as its original definition.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoInternalsAcrossProductionAssembliesAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0106";

    private const string Category = "Denice.Architecture";

    private const string MessageFormat =
        "'{0}' uses '{1}', which is internal to the production assembly '{2}'; production assemblies must not use each other's internals";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A production assembly must not use another production assembly's internals",
        messageFormat: MessageFormat,
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A production assembly may use only what another production assembly makes public. Any use of a type or member that is effectively internal there — its own accessibility or a containing type's is internal or private protected, or protected internal used from outside a derived type — compiles only through an InternalsVisibleTo grant, and is reported wherever the language allows it: a call, a member reference, object or delegate creation, an operator or conversion, a cast, typeof, a type test or pattern, a generic argument, an attribute, a base class or interface, a constraint, or a member signature. Test and analyzer assemblies, and an assembly's own internals, are never reported.");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule);

    private static readonly ImmutableArray<OperationKind> UseKinds = ImmutableArray.Create(
        OperationKind.Invocation,
        OperationKind.FieldReference,
        OperationKind.PropertyReference,
        OperationKind.EventReference,
        OperationKind.MethodReference,
        OperationKind.ObjectCreation,
        OperationKind.DelegateCreation,
        OperationKind.Conversion,
        OperationKind.Binary,
        OperationKind.Unary,
        OperationKind.Increment,
        OperationKind.Decrement,
        OperationKind.CompoundAssignment,
        OperationKind.TypeOf,
        OperationKind.SizeOf,
        OperationKind.DefaultValue,
        OperationKind.IsType,
        OperationKind.DeclarationPattern,
        OperationKind.TypePattern,
        OperationKind.RecursivePattern,
        OperationKind.ArrayCreation,
        OperationKind.CatchClause,
        OperationKind.LocalFunction,
        OperationKind.AnonymousFunction,
        OperationKind.NameOf);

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

            var gate = new Gate(startContext.Compilation, categories);
            DeclaredTypeScanner.RegisterDeclarations(startContext, gate.CarriedType);
            startContext.RegisterOperationAction(gate.AnalyzeOperation, UseKinds);
            startContext.RegisterSymbolAction(gate.AnalyzeMember, SymbolKind.Method, SymbolKind.Property, SymbolKind.Event);
            startContext.RegisterSyntaxNodeAction(
                gate.AnalyzeWrittenType,
                SyntaxKind.SimpleBaseType,
                SyntaxKind.PrimaryConstructorBaseType,
                SyntaxKind.TypeConstraint);
        });
    }

    /// <summary>
    /// The rule for one production compilation: which symbols it may not use, and the readers that find them in each
    /// position. A symbol is out of bounds when it is declared in another production assembly and is not reachable
    /// there as public from the site that uses it.
    /// </summary>
    private sealed class Gate(Compilation compilation, BinaryCategories categories)
    {
        private readonly string usingAssembly = compilation.AssemblyName ?? string.Empty;

        /// <summary>The <see cref="DeclaredTypeScanner"/> inspector: a declared field, property, method or local type
        /// is reported for the first out-of-bounds type its tree reaches.</summary>
        internal Diagnostic? CarriedType(ITypeSymbol declaredType, ISymbol declaringSymbol, Location location)
        {
            ISymbol? found = OutOfBoundsTypes(declaredType, declaringSymbol).FirstOrDefault();
            return found is null ? null : Create(location, found);
        }

        internal void AnalyzeOperation(OperationAnalysisContext context)
        {
            IOperation operation = context.Operation;
            ISymbol useSite = context.ContainingSymbol;
            foreach (ISymbol used in Used(operation, useSite, context).Distinct(SymbolEqualityComparer.Default))
            {
                context.ReportDiagnostic(Create(UseLocation(operation.Syntax), used));
            }
        }

        internal void AnalyzeMember(SymbolAnalysisContext context)
        {
            ISymbol member = context.Symbol;
            if (member.IsImplicitlyDeclared || member.Locations.Length == 0)
            {
                return;
            }

            IEnumerable<ISymbol> used = member switch
            {
                IMethodSymbol method => Overridden(method.OverriddenMethod, member),
                IPropertySymbol property => Overridden(property.OverriddenProperty, member)
                    .Concat(property.Parameters.SelectMany(parameter => OutOfBoundsTypes(parameter.Type, member))),
                IEventSymbol @event => Overridden(@event.OverriddenEvent, member)
                    .Concat(OutOfBoundsTypes(@event.Type, member)),
                _ => Enumerable.Empty<ISymbol>(),
            };

            foreach (ISymbol symbol in used.Distinct(SymbolEqualityComparer.Default))
            {
                context.ReportDiagnostic(Create(member.Locations[0], symbol));
            }
        }

        // A base class, an implemented interface, or a generic constraint: a type written in a declaration that no
        // operation carries.
        internal void AnalyzeWrittenType(SyntaxNodeAnalysisContext context)
        {
            TypeSyntax? written = context.Node switch
            {
                BaseTypeSyntax baseType => baseType.Type,
                TypeConstraintSyntax constraint => constraint.Type,
                _ => null,
            };
            if (written is null || context.ContainingSymbol is not { } useSite)
            {
                return;
            }

            ITypeSymbol? type = context.SemanticModel.GetTypeInfo(written, context.CancellationToken).Type;
            foreach (ISymbol used in OutOfBoundsTypes(type, useSite))
            {
                context.ReportDiagnostic(Create(written.GetLocation(), used));
            }
        }

        // Effective, not declared, accessibility: the symbol and every type containing it must be reachable without
        // the grant. Public and protected are; internal and private protected never are; protected internal is only
        // from a type derived from the one declaring it.
        private static bool IsReachableWithoutGrant(ISymbol symbol, ISymbol useSite)
        {
            for (ISymbol? current = symbol; current is not null; current = current.ContainingType)
            {
                bool reachable = current.DeclaredAccessibility switch
                {
                    Accessibility.Public or Accessibility.Protected or Accessibility.NotApplicable => true,
                    Accessibility.ProtectedOrInternal => IsInsideDerivedType(useSite, current.ContainingType),
                    _ => false,
                };
                if (!reachable)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsInsideDerivedType(ISymbol useSite, INamedTypeSymbol? declaringType)
        {
            if (declaringType is null)
            {
                return false;
            }

            for (INamedTypeSymbol? enclosing = useSite as INamedTypeSymbol ?? useSite.ContainingType;
                enclosing is not null;
                enclosing = enclosing.ContainingType)
            {
                for (INamedTypeSymbol? type = enclosing; type is not null; type = type.BaseType)
                {
                    if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, declaringType.OriginalDefinition))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool WritesGenericArguments(SyntaxNode syntax)
        {
            SyntaxNode named = syntax is InvocationExpressionSyntax invocation ? invocation.Expression : syntax;
            return MemberName(named) is GenericNameSyntax;
        }

        private static bool IsWrittenParameter(IParameterSymbol parameter)
        {
            return parameter.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax() is ParameterSyntax { Type: not null });
        }

        // Where a use is reported: the member name of a member access or a call through one, so a fluent chain spread
        // over several lines reports each use on its own line; any other operation at its whole syntax.
        private static Location UseLocation(SyntaxNode syntax)
        {
            SyntaxNode named = syntax is InvocationExpressionSyntax invocation ? invocation.Expression : syntax;
            return (MemberName(named) ?? syntax).GetLocation();
        }

        private static SimpleNameSyntax? MemberName(SyntaxNode syntax)
        {
            return syntax switch
            {
                MemberAccessExpressionSyntax access => access.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                SimpleNameSyntax simple => simple,
                _ => null,
            };
        }

        private IEnumerable<ISymbol> Used(IOperation operation, ISymbol useSite, OperationAnalysisContext context)
        {
            return operation switch
            {
                IInvocationOperation invocation => Member(invocation.TargetMethod, invocation.Syntax, useSite),
                IMemberReferenceOperation reference => Member(reference.Member, reference.Syntax, useSite),
                IObjectCreationOperation creation => creation.Constructor is { } constructor
                    ? Member(constructor, creation.Syntax, useSite).Concat(TypeArguments(creation.Type, useSite))
                    : OutOfBoundsTypes(creation.Type, useSite),
                IDelegateCreationOperation delegateCreation
                    when delegateCreation.Syntax is ObjectCreationExpressionSyntax => OutOfBoundsTypes(delegateCreation.Type, useSite),
                IConversionOperation conversion => Operator(conversion.OperatorMethod, useSite)
                    .Concat(conversion.Syntax is CastExpressionSyntax or BinaryExpressionSyntax
                        ? OutOfBoundsTypes(conversion.Type, useSite)
                        : Enumerable.Empty<ISymbol>()),
                IBinaryOperation binary => Operator(binary.OperatorMethod, useSite),
                IUnaryOperation unary => Operator(unary.OperatorMethod, useSite),
                IIncrementOrDecrementOperation step => Operator(step.OperatorMethod, useSite),
                ICompoundAssignmentOperation compound => Operator(compound.OperatorMethod, useSite),
                ITypeOfOperation typeOf => OutOfBoundsTypes(typeOf.TypeOperand, useSite),
                ISizeOfOperation sizeOf => OutOfBoundsTypes(sizeOf.TypeOperand, useSite),
                IDefaultValueOperation defaultValue
                    when defaultValue.Syntax is DefaultExpressionSyntax => OutOfBoundsTypes(defaultValue.Type, useSite),
                IIsTypeOperation isType => OutOfBoundsTypes(isType.TypeOperand, useSite),
                IDeclarationPatternOperation declaration => OutOfBoundsTypes(declaration.MatchedType, useSite),
                ITypePatternOperation typePattern => OutOfBoundsTypes(typePattern.MatchedType, useSite),
                IRecursivePatternOperation recursive => OutOfBoundsTypes(recursive.MatchedType, useSite)
                    .Concat(OutOfBounds(recursive.DeconstructSymbol, useSite)),
                IArrayCreationOperation array => OutOfBoundsTypes(array.Type, useSite),
                ICatchClauseOperation catchClause => OutOfBoundsTypes(catchClause.ExceptionType, useSite),
                ILocalFunctionOperation localFunction => Signature(localFunction.Symbol, useSite, explicitOnly: false),
                IAnonymousFunctionOperation lambda => Signature(lambda.Symbol, useSite, explicitOnly: true),
                INameOfOperation nameOf => NameOf(nameOf, useSite, context),
                _ => Enumerable.Empty<ISymbol>(),
            };
        }

        // A member a compilation binds: the member itself (a reduced extension method as the method it was reduced
        // from), the generic arguments the source wrote for it, and — when the member is static, so its type is
        // written in front of it — the generic arguments of that type.
        private IEnumerable<ISymbol> Member(ISymbol member, SyntaxNode syntax, ISymbol useSite)
        {
            ISymbol definition = member is IMethodSymbol { ReducedFrom: { } reducedFrom } ? reducedFrom : member;
            IEnumerable<ISymbol> used = OutOfBounds(definition, useSite);

            if (member is IMethodSymbol { IsGenericMethod: true } method && WritesGenericArguments(syntax))
            {
                used = used.Concat(method.TypeArguments.SelectMany(argument => OutOfBoundsTypes(argument, useSite)));
            }

            if (member.IsStatic && member.ContainingType is { } containingType)
            {
                used = used.Concat(TypeArguments(containingType, useSite));
            }

            return used;
        }

        private IEnumerable<ISymbol> TypeArguments(ITypeSymbol? type, ISymbol useSite)
        {
            return type is INamedTypeSymbol named
                ? named.TypeArguments.SelectMany(argument => OutOfBoundsTypes(argument, useSite))
                : Enumerable.Empty<ISymbol>();
        }

        private IEnumerable<ISymbol> Operator(IMethodSymbol? operatorMethod, ISymbol useSite)
        {
            return operatorMethod is null ? Enumerable.Empty<ISymbol>() : OutOfBounds(operatorMethod, useSite);
        }

        private IEnumerable<ISymbol> Overridden(ISymbol? overridden, ISymbol useSite)
        {
            return overridden is null ? Enumerable.Empty<ISymbol>() : OutOfBounds(overridden, useSite);
        }

        // A local function's whole signature is written; a lambda's parameter and return types only when the source
        // writes them, since an inferred lambda type is carried by the declaration or call that gave it.
        private IEnumerable<ISymbol> Signature(IMethodSymbol function, ISymbol useSite, bool explicitOnly)
        {
            IEnumerable<ITypeSymbol> types = function.Parameters
                .Where(parameter => !explicitOnly || IsWrittenParameter(parameter))
                .Select(parameter => parameter.Type);
            if (!explicitOnly || function.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax() is ParenthesizedLambdaExpressionSyntax { ReturnType: not null }))
            {
                types = types.Concat(new[] { function.ReturnType });
            }

            return types.SelectMany(type => OutOfBoundsTypes(type, useSite));
        }

        private IEnumerable<ISymbol> NameOf(INameOfOperation nameOf, ISymbol useSite, OperationAnalysisContext context)
        {
            SymbolInfo info = nameOf.SemanticModel!.GetSymbolInfo(nameOf.Argument.Syntax, context.CancellationToken);
            IEnumerable<ISymbol> candidates = info.Symbol is { } bound ? new[] { bound } : info.CandidateSymbols;
            return candidates.SelectMany(candidate => candidate is ITypeSymbol type
                ? OutOfBoundsTypes(type, useSite)
                : OutOfBounds(candidate, useSite));
        }

        // Every out-of-bounds named type in a type's tree, each once. TypeTree owns the walk; the leaf test collects
        // and answers false so the walk visits the whole tree.
        private IEnumerable<ISymbol> OutOfBoundsTypes(ITypeSymbol? type, ISymbol useSite)
        {
            var found = new List<ISymbol>();
            TypeTree.Any(type, named =>
            {
                found.AddRange(OutOfBounds(named, useSite));
                return false;
            });
            return found.Distinct(SymbolEqualityComparer.Default);
        }

        // The symbol as its original definition, when it is declared in another production assembly and is not
        // reachable there as public from the use site.
        private IEnumerable<ISymbol> OutOfBounds(ISymbol? symbol, ISymbol useSite)
        {
            ISymbol? definition = symbol?.OriginalDefinition;
            if (definition is null
                || definition.ContainingAssembly is not { } declaringAssembly
                || SymbolEqualityComparer.Default.Equals(declaringAssembly, compilation.Assembly)
                || categories.CategoryOf(declaringAssembly.Name) != BinaryCategory.Production
                || IsReachableWithoutGrant(definition, useSite))
            {
                return Enumerable.Empty<ISymbol>();
            }

            return new[] { definition };
        }

        private Diagnostic Create(Location location, ISymbol used)
        {
            return Diagnostic.Create(
                Rule, location, usingAssembly, used.ToDisplayString(), used.ContainingAssembly.Name);
        }
    }
}
