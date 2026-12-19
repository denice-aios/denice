// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Native names, over one compilation: an integer a native library hands back as the name of a resource it made (a GL
/// texture or framebuffer from <c>glGenTextures</c>, a program from <c>glCreateProgram</c>, a CUDA device pointer from
/// <c>cuMemAlloc</c>), which is a native resource although it is not a native value. A value is a native name when it
/// comes from a native creation's integer out argument or return (<see cref="NativeThings.IsNameCreation"/>), and every
/// local, field, property, parameter or method return it is stored in, passed to or returned from carries it on (followed
/// to a fixed point at the compilation's end). What the compilation cannot see (a member of another assembly) is kept as
/// a candidate: the native owners report (DN0119) joins it with that assembly's own report of the members that carry a
/// native name.
/// </summary>
internal sealed class NativeNames
{
    // A value's sources: the symbols it is read from, or Seed when it is made by a native creation.
    private static readonly ISymbol[] NoSources = System.Array.Empty<ISymbol>();

    private readonly IAssemblySymbol _assembly;
    private readonly ConcurrentBag<(ISymbol Target, ISymbol[] Sources, bool Seed)> _edges = new();
    private readonly ConcurrentBag<Call> _calls = new();

    /// <summary>Initializes a new instance of the <see cref="NativeNames"/> class.</summary>
    /// <param name="assembly">The compilation's own assembly.</param>
    internal NativeNames(IAssemblySymbol assembly)
    {
        _assembly = assembly;
    }

    /// <summary>Gets the operation kinds <see cref="OnOperation"/> reads.</summary>
    internal static OperationKind[] Kinds { get; } =
    {
        OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.SimpleAssignment, OperationKind.VariableDeclarator,
        OperationKind.Return, OperationKind.FieldInitializer, OperationKind.PropertyInitializer,
    };

    /// <summary>The key a member is joined on across assemblies: <c>type::member</c>.</summary>
    /// <param name="member">The member.</param>
    /// <returns>The key.</returns>
    internal static string KeyOf(ISymbol member) =>
        (member.ContainingType?.OriginalDefinition.ToDisplayString() ?? string.Empty) + "::" + (member is IParameterSymbol parameter
            ? parameter.ContainingSymbol.Name + "(" + parameter.Name + ")"
            : member.Name);

    /// <summary>Reads one operation: where a native name may flow, and each call that may hand one on.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="containing">The symbol it is written in.</param>
    internal void OnOperation(IOperation operation, ISymbol containing)
    {
        switch (operation)
        {
            case IInvocationOperation invocation:
                OnCall(invocation.TargetMethod, invocation.Arguments, invocation, containing);
                break;
            case IObjectCreationOperation { Constructor: { } constructor } creation:
                OnCall(constructor, creation.Arguments, creation, containing);
                break;
            case ISimpleAssignmentOperation assignment when SymbolOf(assignment.Target) is { } target:
                Flow(target, assignment.Value);
                break;
            case IVariableDeclaratorOperation { Initializer: { } initializer } declarator:
                Flow(declarator.Symbol, initializer.Value);
                break;
            case IReturnOperation { ReturnedValue: { } returned } when ReturnOf(containing) is { } method:
                Flow(method, returned);
                break;
            case IFieldInitializerOperation field:
                foreach (IFieldSymbol initialized in field.InitializedFields)
                {
                    Flow(initialized, field.Value);
                }

                break;
            case IPropertyInitializerOperation property:
                foreach (IPropertySymbol initialized in property.InitializedProperties)
                {
                    Flow(initialized, property.Value);
                }

                break;
        }
    }

    /// <summary>Resolves the flows: every symbol of this compilation that carries a native name.</summary>
    /// <returns>The carriers.</returns>
    internal HashSet<ISymbol> Carriers()
    {
        var carriers = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        (ISymbol Target, ISymbol[] Sources, bool Seed)[] edges = _edges.ToArray();
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach ((ISymbol target, ISymbol[] sources, bool seed) in edges)
            {
                if ((seed || sources.Any(carriers.Contains)) && carriers.Add(target))
                {
                    changed = true;
                }
            }
        }

        return carriers;
    }

    /// <summary>For each symbol of this compilation, the members of other assemblies its value is read from (followed to a
    /// fixed point): a crossing that depends on one of them is a candidate, decided by that assembly's own names.</summary>
    /// <returns>The other assemblies' members by symbol, as join keys.</returns>
    internal Dictionary<ISymbol, HashSet<string>> ExternalSources()
    {
        var external = new Dictionary<ISymbol, HashSet<string>>(SymbolEqualityComparer.Default);
        (ISymbol Target, ISymbol[] Sources, bool Seed)[] edges = _edges.ToArray();
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach ((ISymbol target, ISymbol[] sources, bool _) in edges)
            {
                foreach (string key in sources.SelectMany(source => KeysOf(source, external)).ToArray())
                {
                    if (!external.TryGetValue(target, out HashSet<string>? keys))
                    {
                        external[target] = keys = new HashSet<string>(StringComparer.Ordinal);
                    }

                    changed |= keys.Add(key);
                }
            }
        }

        return external;
    }

    /// <summary>The calls that hand a native name from one type to another: crossings this compilation decides, and
    /// candidates whose source is a member of another assembly.</summary>
    /// <param name="carriers">The carriers (<see cref="Carriers"/>).</param>
    /// <returns>Each call's caller, callee, what crosses, location, and the other assembly's member it depends on (null
    /// when decided here).</returns>
    internal IEnumerable<(INamedTypeSymbol Caller, IMethodSymbol Callee, string Crosses, Location Where, string? DependsOn)> Crossings(HashSet<ISymbol> carriers)
    {
        Dictionary<ISymbol, HashSet<string>> external = ExternalSources();
        foreach (Call call in _calls)
        {
            foreach ((IParameterSymbol parameter, ISymbol[] sources, bool seed) in call.Arguments)
            {
                string what = "argument '" + parameter.Name + "' (" + Show(parameter.Type) + ", native name)";
                if (seed || sources.Any(carriers.Contains))
                {
                    yield return (call.Caller, call.Callee, what, call.Where, null);
                }
                else if (sources.SelectMany(source => KeysOf(source, external)).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToArray() is { Length: > 0 } keys)
                {
                    yield return (call.Caller, call.Callee, what, call.Where, string.Join(";", keys));
                }
            }

            if (IsInteger(call.Callee.ReturnType) && call.Callee.MethodKind != MethodKind.Constructor)
            {
                string what = "return (" + Show(call.Callee.ReturnType) + ", native name)";
                if (carriers.Contains(call.Callee))
                {
                    yield return (call.Caller, call.Callee, what, call.Where, null);
                }
                else if (IsElsewhere(call.Callee))
                {
                    yield return (call.Caller, call.Callee, what, call.Where, KeyOf(call.Callee));
                }
            }
        }
    }

    private static string Show(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

    private static bool IsInteger(ITypeSymbol type) => NativeThings.IsInteger(type);

    private static ISymbol? ReturnOf(ISymbol containing) => containing switch
    {
        IMethodSymbol { AssociatedSymbol: IPropertySymbol property } => property,
        IMethodSymbol method => method.OriginalDefinition,
        _ => null,
    };

    private static ISymbol? SymbolOf(IOperation operation) => operation switch
    {
        ILocalReferenceOperation local => local.Local,
        IParameterReferenceOperation parameter => parameter.Parameter.OriginalDefinition,
        IFieldReferenceOperation field => field.Field.OriginalDefinition,
        IPropertyReferenceOperation property => property.Property.OriginalDefinition,
        IDeclarationExpressionOperation declaration => SymbolOf(declaration.Expression),
        _ => null,
    };

    private static IEnumerable<ISymbol> SourcesOf(IOperation? value) => value switch
    {
        null => NoSources,
        IConversionOperation conversion => SourcesOf(conversion.Operand),
        IParenthesizedOperation parenthesized => SourcesOf(parenthesized.Operand),
        IConditionalOperation conditional => SourcesOf(conditional.WhenTrue).Concat(SourcesOf(conditional.WhenFalse)),
        ICoalesceOperation coalesce => SourcesOf(coalesce.Value).Concat(SourcesOf(coalesce.WhenNull)),
        IConditionalAccessOperation access => SourcesOf(access.WhenNotNull),
        IInvocationOperation invocation => new ISymbol[] { invocation.TargetMethod.OriginalDefinition },
        _ when SymbolOf(value) is { } symbol => new[] { symbol },
        _ => NoSources,
    };

    private static bool IsSeed(IOperation? value) => value switch
    {
        IConversionOperation conversion => IsSeed(conversion.Operand),
        IParenthesizedOperation parenthesized => IsSeed(parenthesized.Operand),
        IInvocationOperation invocation => NativeThings.IsNameCreation(invocation.TargetMethod) && IsInteger(invocation.TargetMethod.ReturnType)
            && !invocation.TargetMethod.Parameters.Any(parameter => parameter.RefKind is RefKind.Out or RefKind.Ref || parameter.Type is IPointerTypeSymbol),
        _ => false,
    };

    private static ITypeSymbol? TypeOf(ISymbol symbol) => symbol switch
    {
        ILocalSymbol local => local.Type,
        IParameterSymbol parameter => parameter.Type,
        IFieldSymbol field => field.Type,
        IPropertySymbol property => property.Type,
        IMethodSymbol method => method.ReturnType,
        _ => null,
    };

    // The other assemblies' members a source is read from: itself when it is one, else what reaches it.
    private IEnumerable<string> KeysOf(ISymbol source, Dictionary<ISymbol, HashSet<string>> external)
    {
        if (IsElsewhere(source))
        {
            return new[] { KeyOf(source) };
        }

        return external.TryGetValue(source, out HashSet<string>? keys) ? keys : Enumerable.Empty<string>();
    }

    private bool IsElsewhere(ISymbol symbol) =>
        symbol is not ILocalSymbol && !SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, _assembly)
        && ServiceType.IsDenice(symbol.ContainingAssembly);

    private void Flow(ISymbol target, IOperation value)
    {
        if (TypeOf(target) is { } type && IsInteger(type))
        {
            _edges.Add((target, SourcesOf(value).ToArray(), IsSeed(value)));
        }
    }

    private void OnCall(IMethodSymbol method, IEnumerable<IArgumentOperation> arguments, IOperation call, ISymbol containing)
    {
        bool creates = NativeThings.IsNameCreation(method);
        var passed = new List<(IParameterSymbol, ISymbol[], bool)>();
        foreach (IArgumentOperation argument in arguments.Where(argument => argument.Parameter is not null && IsInteger(argument.Parameter.Type)))
        {
            IParameterSymbol parameter = argument.Parameter!.OriginalDefinition;
            if (argument.Parameter.RefKind == RefKind.Out)
            {
                if (SymbolOf(argument.Value) is { } target)
                {
                    _edges.Add((target, creates ? NoSources : new ISymbol[] { parameter }, creates));
                }

                continue;
            }

            ISymbol[] sources = SourcesOf(argument.Value).ToArray();
            bool seed = IsSeed(argument.Value);
            _edges.Add((parameter, sources, seed));
            passed.Add((parameter, sources, seed));
        }

        INamedTypeSymbol? caller = containing as INamedTypeSymbol ?? containing.ContainingType;
        if (caller is not null && !PInvoke.IsPInvoke(method) && !NativeThings.IsNativeDelegateInvoke(method) && ServiceType.IsDenice(method.ContainingType.ContainingAssembly)
            && !SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, caller.OriginalDefinition))
        {
            _calls.Add(new Call(caller.OriginalDefinition, method.OriginalDefinition, passed, call.Syntax.GetLocation()));
        }
    }

    // One call from one type to another, with the integer arguments it passes.
    private sealed class Call
    {
        internal Call(INamedTypeSymbol caller, IMethodSymbol callee, List<(IParameterSymbol Parameter, ISymbol[] Sources, bool Seed)> arguments, Location where)
        {
            Caller = caller;
            Callee = callee;
            Arguments = arguments;
            Where = where;
        }

        internal INamedTypeSymbol Caller { get; }

        internal IMethodSymbol Callee { get; }

        internal List<(IParameterSymbol Parameter, ISymbol[] Sources, bool Seed)> Arguments { get; }

        internal Location Where { get; }
    }
}
