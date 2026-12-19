// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Reads one method body for DN0118: every heap allocation in it and every call it makes. A lambda's or local function's
/// body is not part of the method that holds it: a lambda is an allocation (its delegate), and a local function is read as
/// a method of its own, followed where it is called. The operand of a <c>throw</c>, and a <c>catch</c>'s filter and handler,
/// are not read: they run only on the way to or after a throw.
/// </summary>
internal sealed class AllocationWalker : OperationWalker
{
    private readonly List<AllocationFact> _facts = [];
    private readonly Dictionary<IMethodSymbol, IReadOnlyList<AllocationFact>> _localFunctions;

    private AllocationWalker(Dictionary<IMethodSymbol, IReadOnlyList<AllocationFact>> localFunctions)
    {
        _localFunctions = localFunctions;
    }

    /// <inheritdoc />
    public override void VisitAttribute(IAttributeOperation operation)
    {
        // An attribute is metadata: its arguments run when it is read by reflection, not when the method runs.
    }

    /// <inheritdoc />
    public override void VisitObjectCreation(IObjectCreationOperation operation)
    {
        if (operation.Type is { IsReferenceType: true } type)
        {
            Allocates("creates a " + Name(type), operation);
        }
        else if (operation.Constructor is { IsImplicitlyDeclared: false } constructor)
        {
            Calls(constructor, dispatched: false, operation);
        }

        base.VisitObjectCreation(operation);
    }

    /// <inheritdoc />
    public override void VisitTypeParameterObjectCreation(ITypeParameterObjectCreationOperation operation)
    {
        if (operation.Type is not ITypeParameterSymbol { HasValueTypeConstraint: true })
        {
            Allocates("creates a " + Name(operation.Type), operation);
        }

        base.VisitTypeParameterObjectCreation(operation);
    }

    /// <inheritdoc />
    public override void VisitArrayCreation(IArrayCreationOperation operation)
    {
        bool parameters = operation.IsImplicit && operation.Parent is IArgumentOperation { ArgumentKind: ArgumentKind.ParamArray };
        bool empty = operation.DimensionSizes.All(size => size.ConstantValue is { HasValue: true, Value: 0 });
        if (!(parameters && empty))
        {
            Allocates(parameters ? "passes a params array" : "creates an array of " + Name(operation.Type), operation);
        }

        base.VisitArrayCreation(operation);
    }

    /// <inheritdoc />
    public override void VisitAnonymousFunction(IAnonymousFunctionOperation operation) =>
        Allocates("makes a delegate from a lambda", operation);

    /// <inheritdoc />
    public override void VisitDelegateCreation(IDelegateCreationOperation operation) =>
        Allocates(operation.Target is IAnonymousFunctionOperation ? "makes a delegate from a lambda" : "makes a delegate from a method", operation);

    /// <inheritdoc />
    public override void VisitLocalFunction(ILocalFunctionOperation operation)
    {
        if (operation.Body is { } body)
        {
            _localFunctions[operation.Symbol] = Read(body, _localFunctions);
        }
    }

    /// <inheritdoc />
    public override void VisitConversion(IConversionOperation operation)
    {
        if (string.Equals(operation.Language, LanguageNames.CSharp, System.StringComparison.Ordinal) && operation.GetConversion().IsBoxing)
        {
            Allocates("boxes a " + Name(operation.Operand.Type), operation);
        }

        CallsOperator(operation.OperatorMethod, operation);
        base.VisitConversion(operation);
    }

    /// <inheritdoc />
    public override void VisitBinaryOperator(IBinaryOperation operation)
    {
        if (operation.OperatorKind == BinaryOperatorKind.Add && IsString(operation.Type) && !operation.ConstantValue.HasValue)
        {
            Allocates("concatenates strings", operation);
        }

        CallsOperator(operation.OperatorMethod, operation);
        base.VisitBinaryOperator(operation);
    }

    /// <inheritdoc />
    public override void VisitCompoundAssignment(ICompoundAssignmentOperation operation)
    {
        if (operation.OperatorKind == BinaryOperatorKind.Add && IsString(operation.Type))
        {
            Allocates("concatenates strings", operation);
        }

        CallsOperator(operation.OperatorMethod, operation);
        base.VisitCompoundAssignment(operation);
    }

    /// <inheritdoc />
    public override void VisitUnaryOperator(IUnaryOperation operation)
    {
        CallsOperator(operation.OperatorMethod, operation);
        base.VisitUnaryOperator(operation);
    }

    /// <inheritdoc />
    public override void VisitIncrementOrDecrement(IIncrementOrDecrementOperation operation)
    {
        CallsOperator(operation.OperatorMethod, operation);
        base.VisitIncrementOrDecrement(operation);
    }

    /// <inheritdoc />
    public override void VisitInterpolatedString(IInterpolatedStringOperation operation)
    {
        if (!operation.ConstantValue.HasValue)
        {
            Allocates("formats an interpolated string", operation);
        }

        base.VisitInterpolatedString(operation);
    }

    /// <inheritdoc />
    public override void VisitFieldReference(IFieldReferenceOperation operation)
    {
        if (operation.Field.GetAttributes().Any(attribute => attribute.AttributeClass is { Name: "ThreadStaticAttribute", ContainingNamespace.Name: "System" }))
        {
            // The runtime makes a thread's storage for a type's thread statics, a managed array, on that thread's first use.
            _facts.Add(AllocationFact.Allocates("reads the [ThreadStatic] field '" + operation.Field.Name + "', whose storage the runtime allocates on each thread's first use", operation.Syntax.GetLocation()));
        }
        else if (operation.Field is { IsStatic: true, IsConst: false, ContainingType: { } type })
        {
            _facts.Add(AllocationFact.Touches(type, operation.Syntax.GetLocation()));
        }

        base.VisitFieldReference(operation);
    }

    /// <inheritdoc />
    public override void VisitInvocation(IInvocationOperation operation)
    {
        // A virtual call on a sealed type or a struct reaches the member it names.
        Calls(operation.TargetMethod, operation.IsVirtual && Dispatched(operation.TargetMethod, operation.Instance) && operation.Instance?.Type is not { IsValueType: true }, operation);
        base.VisitInvocation(operation);
    }

    /// <inheritdoc />
    public override void VisitPropertyReference(IPropertyReferenceOperation operation)
    {
        bool dispatched = Dispatched(operation.Property, operation.Instance);
        foreach (IMethodSymbol accessor in Accessors(operation))
        {
            Calls(accessor, dispatched, operation);
        }

        base.VisitPropertyReference(operation);
    }

    /// <inheritdoc />
    public override void VisitImplicitIndexerReference(IImplicitIndexerReferenceOperation operation)
    {
        IMethodSymbol? indexer = operation.IndexerSymbol switch
        {
            IMethodSymbol method => method,
            IPropertySymbol property => property.GetMethod,
            _ => null,
        };
        if (indexer is not null)
        {
            Calls(indexer, dispatched: false, operation);
        }

        base.VisitImplicitIndexerReference(operation);
    }

    /// <inheritdoc />
    public override void VisitRangeOperation(IRangeOperation operation)
    {
        if (operation.Method is { } method)
        {
            Calls(method, dispatched: false, operation);
        }

        base.VisitRangeOperation(operation);
    }

    /// <inheritdoc />
    public override void VisitCollectionExpression(ICollectionExpressionOperation operation)
    {
        bool span = IsSpan(operation.Type) && !operation.Elements.Any(element => element is ISpreadOperation);
        bool emptyArray = operation.Type is IArrayTypeSymbol && operation.Elements.IsEmpty;
        if (!span && !emptyArray)
        {
            Allocates("creates a collection " + Name(operation.Type), operation);
        }

        base.VisitCollectionExpression(operation);
    }

    /// <inheritdoc />
    public override void VisitForEachLoop(IForEachLoopOperation operation)
    {
        ForEach(operation);
        base.VisitForEachLoop(operation);
    }

    /// <inheritdoc />
    public override void VisitUsing(IUsingOperation operation)
    {
        Allocates("disposes through a using, whose Dispose is not followed", operation);
        base.VisitUsing(operation);
    }

    /// <inheritdoc />
    public override void VisitUsingDeclaration(IUsingDeclarationOperation operation)
    {
        Allocates("disposes through a using, whose Dispose is not followed", operation);
        base.VisitUsingDeclaration(operation);
    }

    /// <inheritdoc />
    public override void VisitThrow(IThrowOperation operation)
    {
        // Runs only to throw: what it makes is the failure's, not the method's work.
    }

    /// <inheritdoc />
    public override void VisitCatchClause(ICatchClauseOperation operation)
    {
        // A catch's filter and handler run only after something threw: what they make is the failure's.
    }

    /// <inheritdoc />
    public override void VisitEventAssignment(IEventAssignmentOperation operation)
    {
        Allocates("subscribes to or unsubscribes from an event", operation);
        base.VisitEventAssignment(operation);
    }

    /// <inheritdoc />
    public override void VisitRaiseEvent(IRaiseEventOperation operation)
    {
        Allocates("raises an event, whose handlers are not known", operation);
        base.VisitRaiseEvent(operation);
    }

    /// <inheritdoc />
    public override void VisitAnonymousObjectCreation(IAnonymousObjectCreationOperation operation)
    {
        Allocates("creates an anonymous object", operation);
        base.VisitAnonymousObjectCreation(operation);
    }

    /// <inheritdoc />
    public override void VisitWith(IWithOperation operation)
    {
        if (operation.Type is { IsReferenceType: true } type)
        {
            Allocates("copies a " + Name(type) + " with 'with'", operation);
        }

        base.VisitWith(operation);
    }

    /// <inheritdoc />
    public override void VisitIsType(IIsTypeOperation operation)
    {
        if (operation.ValueOperand.Type is { IsValueType: true } && operation.TypeOperand.IsReferenceType)
        {
            Allocates("boxes a " + Name(operation.ValueOperand.Type) + " to test its type", operation);
        }

        base.VisitIsType(operation);
    }

    /// <inheritdoc />
    public override void VisitDeclarationPattern(IDeclarationPatternOperation operation)
    {
        BoxesToMatch(operation.InputType, operation.MatchedType, operation);
        base.VisitDeclarationPattern(operation);
    }

    /// <inheritdoc />
    public override void VisitTypePattern(ITypePatternOperation operation)
    {
        BoxesToMatch(operation.InputType, operation.MatchedType, operation);
        base.VisitTypePattern(operation);
    }

    /// <inheritdoc />
    public override void VisitAwait(IAwaitOperation operation)
    {
        Allocates("awaits", operation);
        base.VisitAwait(operation);
    }

    /// <inheritdoc />
    public override void VisitDynamicInvocation(IDynamicInvocationOperation operation)
    {
        Allocates("calls through dynamic", operation);
        base.VisitDynamicInvocation(operation);
    }

    /// <inheritdoc />
    public override void VisitDynamicMemberReference(IDynamicMemberReferenceOperation operation)
    {
        Allocates("reads through dynamic", operation);
        base.VisitDynamicMemberReference(operation);
    }

    /// <inheritdoc />
    public override void VisitDynamicObjectCreation(IDynamicObjectCreationOperation operation)
    {
        Allocates("creates through dynamic", operation);
        base.VisitDynamicObjectCreation(operation);
    }

    /// <inheritdoc />
    public override void VisitFunctionPointerInvocation(IFunctionPointerInvocationOperation operation)
    {
        // An unmanaged function pointer calls native code, which allocates no managed memory.
        if (operation.GetFunctionPointerSignature().CallingConvention == System.Reflection.Metadata.SignatureCallingConvention.Default)
        {
            Allocates("calls a managed function pointer, whose target is not known", operation);
        }

        base.VisitFunctionPointerInvocation(operation);
    }

    /// <summary>Reads a body.</summary>
    /// <param name="body">The body's operation.</param>
    /// <param name="localFunctions">Receives the facts of each local function declared in it, by its symbol.</param>
    /// <returns>The body's facts.</returns>
    internal static IReadOnlyList<AllocationFact> Read(IOperation body, Dictionary<IMethodSymbol, IReadOnlyList<AllocationFact>> localFunctions)
    {
        var walker = new AllocationWalker(localFunctions);
        walker.Visit(body);
        return walker._facts;
    }

    // The span types a collection expression fills without the heap when nothing is spread into it.
    private static bool IsSpan(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "Span" or "ReadOnlySpan", Arity: 1, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };

    private static bool IsString(ITypeSymbol? type) => type?.SpecialType == SpecialType.System_String;

    private static string Name(ITypeSymbol? type) => type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "value";

    // A call's target is chosen at run time when the member is abstract, virtual, an override or an interface member, it
    // is reached through an instance (not base.), and neither the member nor its type is sealed.
    private static bool Dispatched(ISymbol member, IOperation? instance) =>
        !member.IsStatic
        && instance is not { Syntax: BaseExpressionSyntax }
        && (member.IsAbstract || member.IsVirtual || member.IsOverride || member.ContainingType.TypeKind == TypeKind.Interface)
        && !member.IsSealed
        && !member.ContainingType.IsSealed;

    // The accessors a property reference runs: the setter when it is assigned, both when it is read and written, else the getter.
    private static IEnumerable<IMethodSymbol> Accessors(IPropertyReferenceOperation operation)
    {
        IPropertySymbol property = operation.Property;
        bool written = (operation.Parent is IAssignmentOperation assignment && assignment.Target == operation)
            || operation.Parent is IIncrementOrDecrementOperation;
        bool onlyWritten = operation.Parent is ISimpleAssignmentOperation simple && simple.Target == operation;
        if (written && property.SetMethod is { } setter)
        {
            yield return setter;
        }

        if (!onlyWritten && property.GetMethod is { } getter)
        {
            yield return getter;
        }
    }

    private void ForEach(IForEachLoopOperation operation)
    {
        if (operation.IsAsynchronous)
        {
            Allocates("loops with await foreach", operation);
            return;
        }

        ITypeSymbol? collection = (operation.Collection as IConversionOperation)?.Operand.Type ?? operation.Collection.Type;
        if (collection is IArrayTypeSymbol { IsSZArray: true } || IsString(collection))
        {
            return; // Compiled to an index loop.
        }

        if (operation.Syntax is not CommonForEachStatementSyntax syntax || operation.SemanticModel is not { } model)
        {
            return;
        }

        ForEachStatementInfo info = model.GetForEachStatementInfo(syntax);
        if (info.GetEnumeratorMethod is not { } getEnumerator)
        {
            return;
        }

        if (getEnumerator.ReturnType.IsReferenceType)
        {
            Allocates("loops with foreach over a class enumerator (" + Name(getEnumerator.ReturnType) + ")", operation);
            return;
        }

        Calls(getEnumerator, dispatched: false, operation);
        if (info.MoveNextMethod is { } moveNext)
        {
            Calls(moveNext, dispatched: false, operation);
        }

        if (info.CurrentProperty?.GetMethod is { } current)
        {
            Calls(current, dispatched: false, operation);
        }
    }

    private void BoxesToMatch(ITypeSymbol input, ITypeSymbol? matched, IOperation operation)
    {
        if (input.IsValueType && matched is { IsReferenceType: true })
        {
            Allocates("boxes a " + Name(input) + " to match a pattern", operation);
        }
    }

    private void CallsOperator(IMethodSymbol? method, IOperation operation)
    {
        if (method is not null)
        {
            Calls(method, dispatched: false, operation);
        }
    }

    private void Allocates(string what, IOperation operation) => _facts.Add(AllocationFact.Allocates(what, operation.Syntax.GetLocation()));

    private void Calls(IMethodSymbol target, bool dispatched, IOperation operation) =>
        _facts.Add(AllocationFact.Calls(target, dispatched, operation.Syntax.GetLocation()));
}
