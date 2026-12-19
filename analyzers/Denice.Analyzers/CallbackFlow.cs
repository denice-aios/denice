// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Follows a native callback's native values through its body, for the callback hand-off report (DN0117). A native value is
/// <c>nint</c>, <c>nuint</c>, a pointer or a function pointer (<see cref="NativeThings.IsRaw"/>).
/// <para>
/// A native parameter is followed from every place the body reads it, through locals it is copied into, casts that keep it
/// native, pointer arithmetic, reads through the pointer that give another native value, and native structs
/// (<c>[StructLayout]</c>) built around it. Each use is classified (<see cref="CallbackHandoffKind"/>): (a) a P/Invoke, a
/// native function pointer call, a check (a comparison, a null or pattern test), a write to native memory, or a return to
/// the native caller stays at the boundary; (b) a cast to a managed type, a read through the pointer that gives a managed
/// value, arithmetic that gives a number, a string format, or a .NET call declared to take a native value that hands back a
/// managed one (<c>GCHandle.FromIntPtr</c>, <c>Marshal.PtrToStringUTF8</c>) converts it; (c) a call to another managed
/// method of the owner class keeps it inside the owner; (d) a call to a method of another class, an interface, a delegate,
/// a .NET method that takes it as a plain value (a collection's <c>Add</c>), a store in a field, property, array or static
/// slot, or a lambda capturing it leaks it to managed code.
/// </para>
/// <para>
/// A native return is followed back to where its value comes from: a P/Invoke, a native function pointer call, a native
/// parameter or native memory stays at the boundary (a); a constant or a managed value made native at the boundary
/// (<c>GCHandle.ToIntPtr</c>, a cast from a number) is converted (b); a managed method of the owner class (c), or another
/// class, interface, delegate, field or property (d), hands it in raw.
/// </para>
/// </summary>
internal sealed class CallbackFlow
{
    private const string PassedRawTo = "passed raw to";
    private const string TakenRawFrom = "taken raw from";
    private const string WrittenToNativeMemory = "written to native memory";
    private const string Operation = " operation";
    private const string ReadFromNativeMemory = "read from native memory";

    private readonly IReadOnlyList<IOperation> _roots;
    private readonly IOperation[] _body;
    private readonly INamedTypeSymbol _owner;
    private readonly string _callbackName;
    private readonly List<CallbackUse> _uses = new();
    private readonly HashSet<ILocalSymbol> _visited = new(SymbolEqualityComparer.Default);

    private CallbackFlow(IReadOnlyList<IOperation> roots, INamedTypeSymbol owner, string callbackName)
    {
        _roots = roots;
        _body = roots.SelectMany(root => root.DescendantsAndSelf()).ToArray();
        _owner = owner;
        _callbackName = callbackName;
    }

    /// <summary>Returns every use the callback makes of one native parameter; a parameter it never reads stays at the
    /// boundary.</summary>
    /// <param name="roots">The callback's body: a method's operation blocks, or a lambda.</param>
    /// <param name="owner">The callback's owner class.</param>
    /// <param name="callbackName">The callback's name, as the report shows it.</param>
    /// <param name="parameter">The native parameter.</param>
    /// <returns>The uses.</returns>
    public static IReadOnlyList<CallbackUse> UsesOf(IReadOnlyList<IOperation> roots, INamedTypeSymbol owner, string callbackName, IParameterSymbol parameter)
    {
        var flow = new CallbackFlow(roots, owner, callbackName);
        foreach (IParameterReferenceOperation read in flow._body.OfType<IParameterReferenceOperation>()
                     .Where(reference => SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter) && !IsWriteTarget(reference)))
        {
            flow.FollowRead(read);
        }

        if (flow._uses.Count == 0)
        {
            flow._uses.Add(CallbackUse.AtBoundary("not used"));
        }

        return flow._uses;
    }

    /// <summary>Returns where every value the callback returns comes from.</summary>
    /// <param name="roots">The callback's body: a method's operation blocks, or a lambda.</param>
    /// <param name="owner">The callback's owner class.</param>
    /// <param name="callbackName">The callback's name, as the report shows it.</param>
    /// <returns>The sources.</returns>
    public static IReadOnlyList<CallbackUse> SourcesOfReturn(IReadOnlyList<IOperation> roots, INamedTypeSymbol owner, string callbackName)
    {
        var flow = new CallbackFlow(roots, owner, callbackName);
        foreach (IReturnOperation returned in flow._body.OfType<IReturnOperation>().Where(flow.IsOwnCode))
        {
            if (returned.ReturnedValue is { } value)
            {
                flow.Source(value);
            }
        }

        if (flow._uses.Count == 0)
        {
            flow._uses.Add(CallbackUse.NotClassified("no return value the check can see"));
        }

        return flow._uses;
    }

    private static string NameOf(ITypeSymbol? type) => type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "?";

    private static string NameOf(ISymbol member) => member is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
        ? "new " + NameOf(constructor.ContainingType)
        : NameOf(member.ContainingType) + "." + member.Name;

    private static ITypeSymbol? TypeOf(IOperation operation) => operation.Type ?? operation.SemanticModel?.GetTypeInfo(operation.Syntax).Type;

    private static bool CarriesRaw(IOperation operation) => TypeOf(operation) is { } type && NativeThings.CarriesRaw(type);

    private static bool IsWriteTarget(IOperation operation) =>
        operation.Parent is IAssignmentOperation assignment && ReferenceEquals(assignment.Target, operation);

    // A read or write through a pointer: an indirection or a pointer element access (which have no operation of their own),
    // or a member of one.
    private static bool IsNativeMemory(IOperation? instance) => instance switch
    {
        null => false,
        { Kind: OperationKind.None } => true,
        IMemberReferenceOperation member => IsNativeMemory(member.Instance),
        _ => TypeOf(instance) is IPointerTypeSymbol,
    };

    private static bool IsComparison(BinaryOperatorKind kind) => kind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals
        or BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual
        or BinaryOperatorKind.ObjectValueEquals or BinaryOperatorKind.ObjectValueNotEquals;

    private static bool IsBoxing(IConversionOperation conversion) =>
        conversion.Operand.Type is { IsValueType: true } && conversion.Type is { IsReferenceType: true };

    // A .NET (or other compiled library) member declared to take a native value: its parameter is native, or it is a member
    // of a native type itself (IntPtr's own methods).
    private static bool TakesNative(IMethodSymbol method, IArgumentOperation? argument) => argument?.Parameter is { } parameter
        ? NativeThings.IsRaw(parameter.OriginalDefinition.Type)
        : NativeThings.IsRaw(method.ContainingType);

    private bool IsOwner(ITypeSymbol? type) =>
        type is INamedTypeSymbol { TypeKind: not TypeKind.Interface } named && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, _owner.OriginalDefinition);

    private bool IsInCompilation(ISymbol symbol) => SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, _owner.ContainingAssembly);

    // Whether an operation runs in the callback itself, not inside a lambda or local function within it.
    private bool IsOwnCode(IOperation operation) => EnclosingFunction(operation) is null;

    private IOperation? EnclosingFunction(IOperation operation)
    {
        for (IOperation? current = operation.Parent; current is not null; current = current.Parent)
        {
            if (_roots.Contains(current))
            {
                return null;
            }

            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                return current;
            }
        }

        return null;
    }

    private void Add(CallbackUse use) => _uses.Add(use);

    private void FollowRead(IOperation read)
    {
        switch (EnclosingFunction(read))
        {
            case ILocalFunctionOperation local:
                Add(CallbackUse.HandedTo(insideOwner: true, "captured by", "local function '" + local.Symbol.Name + "' in " + _callbackName));
                return;
            case IAnonymousFunctionOperation:
                Add(CallbackUse.HandedTo(insideOwner: false, "captured by", "a lambda in " + _callbackName));
                return;
            default:
                Follow(read);
                return;
        }
    }

    // Classifies what the operation holding a native value is used for.
    private void Follow(IOperation value)
    {
        switch (value.Parent)
        {
            case null:
                Add(CallbackUse.NotClassified("a value with no consumer"));
                return;
            case IConversionOperation conversion:
                FollowConversion(conversion);
                return;
            case IArgumentOperation argument:
                FollowArgument(argument);
                return;
            case ISimpleAssignmentOperation assignment when ReferenceEquals(assignment.Value, value):
                Store(assignment.Target);
                return;
            case ISimpleAssignmentOperation:
                Add(CallbackUse.AtBoundary(WrittenToNativeMemory));
                return;
            case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator }:
                FollowLocal(declarator.Symbol);
                return;
            case IReturnOperation:
                Add(CallbackUse.AtBoundary("returned to the native caller"));
                return;
            case IFunctionPointerInvocationOperation:
                Add(CallbackUse.AtBoundary("called as a native function pointer"));
                return;
            case IInvocationOperation invocation when ReferenceEquals(invocation.Instance, value):
                FollowCall(invocation, null);
                return;
            case IMemberReferenceOperation member when ReferenceEquals(member.Instance, value):
                FollowMember(member);
                return;
            case { Kind: OperationKind.None } through:
                FollowPointerRead(through);
                return;
            case { } parent:
                FollowExpression(parent, value);
                return;
        }
    }

    // An operator, check or format the native value is an operand of.
    private void FollowExpression(IOperation parent, IOperation value)
    {
        switch (parent)
        {
            case IBinaryOperation binary:
                FollowResult(binary, IsComparison(binary.OperatorKind) ? CallbackUse.AtBoundary("compared") : CallbackUse.Converted("arithmetic giving '" + NameOf(binary.Type) + "'"));
                return;
            case IUnaryOperation unary:
                FollowResult(unary, CallbackUse.Converted("arithmetic giving '" + NameOf(unary.Type) + "'"));
                return;
            case IIsPatternOperation or IIsTypeOperation or ISwitchOperation or ISwitchExpressionOperation:
                Add(CallbackUse.AtBoundary("checked"));
                return;
            case IConditionalOperation conditional when !ReferenceEquals(conditional.Condition, value):
                Follow(conditional);
                return;
            case ICoalesceOperation or IAddressOfOperation:
                Follow(parent);
                return;
            case IInterpolationOperation:
                Add(CallbackUse.Converted("formatted into a string"));
                return;
            default:
                Add(CallbackUse.NotClassified("used in a " + parent.Kind + Operation));
                return;
        }
    }

    // An operation whose result still carries the native value is followed; otherwise the given use is the answer.
    private void FollowResult(IOperation result, CallbackUse otherwise)
    {
        if (CarriesRaw(result))
        {
            Follow(result);
        }
        else
        {
            Add(otherwise);
        }
    }

    private void FollowConversion(IConversionOperation conversion)
    {
        if ((conversion.Type is { } type && NativeThings.CarriesRaw(type)) || IsBoxing(conversion))
        {
            Follow(conversion);
        }
        else
        {
            Add(CallbackUse.Converted("cast to '" + NameOf(conversion.Type) + "'"));
        }
    }

    // A pointer indirection or element access: a write through it is native memory; a read gives another native value
    // (followed) or a managed one.
    private void FollowPointerRead(IOperation through)
    {
        if (IsWriteTarget(through))
        {
            Add(CallbackUse.AtBoundary(WrittenToNativeMemory));
            return;
        }

        FollowResult(through, CallbackUse.Converted("read through the pointer as '" + NameOf(TypeOf(through)) + "'"));
    }

    private void FollowMember(IMemberReferenceOperation member)
    {
        if (IsWriteTarget(member))
        {
            Add(CallbackUse.AtBoundary(IsNativeMemory(member.Instance) ? WrittenToNativeMemory : "written into its fields"));
            return;
        }

        if (member is IFieldReferenceOperation or IPropertyReferenceOperation)
        {
            FollowResult(member, CallbackUse.Converted("member '" + NameOf(member.Member) + "' read as '" + NameOf(member.Type) + "'"));
            return;
        }

        Add(CallbackUse.NotClassified("used as the instance of " + member.Kind + " '" + NameOf(member.Member) + "'"));
    }

    private void FollowLocal(ILocalSymbol local)
    {
        if (!_visited.Add(local))
        {
            return;
        }

        ILocalReferenceOperation[] reads = _body.OfType<ILocalReferenceOperation>()
            .Where(reference => SymbolEqualityComparer.Default.Equals(reference.Local, local) && !IsWriteTarget(reference) && !reference.IsDeclaration)
            .ToArray();
        if (reads.Length == 0)
        {
            Add(CallbackUse.AtBoundary("copied into local '" + local.Name + "', never read"));
        }

        foreach (ILocalReferenceOperation read in reads)
        {
            FollowRead(read);
        }
    }

    private void Store(IOperation target)
    {
        switch (target)
        {
            case ILocalReferenceOperation local:
                FollowLocal(local.Local);
                return;
            case IMemberReferenceOperation { Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver } } member:
                StoreInNew(member);
                return;
            case IMemberReferenceOperation member when IsNativeMemory(member.Instance):
                Add(CallbackUse.AtBoundary(WrittenToNativeMemory));
                return;
            case IMemberReferenceOperation { Instance: ILocalReferenceOperation local } when local.Type is { IsValueType: true }:
                FollowLocal(local.Local);
                return;
            case IFieldReferenceOperation field:
                Add(CallbackUse.HandedTo(insideOwner: false, field.Field.IsStatic ? "stored in static slot" : "stored in field", NameOf(field.Field)));
                return;
            case IPropertyReferenceOperation property:
                Add(CallbackUse.HandedTo(insideOwner: false, "stored in property", NameOf(property.Property)));
                return;
            case IArrayElementReferenceOperation element:
                Add(CallbackUse.HandedTo(insideOwner: false, "stored in an element of", element.ArrayReference is IMemberReferenceOperation array ? NameOf(array.Member) : NameOf(element.ArrayReference.Type)));
                return;
            case IParameterReferenceOperation parameter:
                Add(CallbackUse.AtBoundary("handed back to the native caller through '" + parameter.Parameter.Name + "'"));
                return;
            case { Kind: OperationKind.None }:
                Add(CallbackUse.AtBoundary(WrittenToNativeMemory));
                return;
            default:
                Add(CallbackUse.NotClassified("stored by a " + target.Kind + Operation));
                return;
        }
    }

    // A member set in an object initializer: a native struct carries the value on; any other object receives it.
    private void StoreInNew(IMemberReferenceOperation member)
    {
        IObjectCreationOperation? creation = member.Parent?.Parent?.Parent as IObjectCreationOperation;
        if (creation?.Type is INamedTypeSymbol made && NativeTypes.HasNativeLayout(made))
        {
            Follow(creation);
            return;
        }

        Add(CallbackUse.HandedTo(insideOwner: false, member.Member is IFieldSymbol ? "stored in field" : "stored in property", NameOf(member.Member)));
    }

    private void FollowArgument(IArgumentOperation argument)
    {
        switch (argument.Parent)
        {
            case IInvocationOperation invocation:
                FollowCall(invocation, argument);
                return;
            case IObjectCreationOperation creation:
                FollowCreation(creation, argument);
                return;
            case IFunctionPointerInvocationOperation:
                Add(CallbackUse.AtBoundary("passed to a native function pointer call"));
                return;
            case { } call:
                Add(CallbackUse.NotClassified("an argument of a " + call.Kind + Operation));
                return;
        }
    }

    // A call given the native value, as an argument or (argument null) as the instance it is called on.
    private void FollowCall(IInvocationOperation invocation, IArgumentOperation? argument)
    {
        IMethodSymbol method = invocation.TargetMethod;
        if (NativeInteropUse.IsPInvokeCall(method) || NativeThings.IsNativeCreation(method))
        {
            Add(CallbackUse.AtBoundary("passed to native call '" + NameOf(method) + "'"));
            return;
        }

        if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            Add(CallbackUse.HandedTo(insideOwner: false, "passed raw to delegate", NameOf(method.ContainingType)));
            return;
        }

        if (argument is not null && invocation.Arguments.FirstOrDefault(other => other.Parameter?.RefKind == RefKind.Ref && other.Value is IFieldReferenceOperation) is { Value: IFieldReferenceOperation slot })
        {
            Add(CallbackUse.HandedTo(insideOwner: false, slot.Field.IsStatic ? "stored in static slot" : "stored in field", NameOf(slot.Field)));
            return;
        }

        if (IsInCompilation(method))
        {
            Add(CallbackUse.HandedTo(IsOwner(method.ContainingType), PassedRawTo, NameOf(method)));
            return;
        }

        if (!TakesNative(method, argument))
        {
            Add(CallbackUse.HandedTo(insideOwner: false, PassedRawTo, NameOf(method)));
            return;
        }

        if (method.ReturnsVoid)
        {
            Add(CallbackUse.AtBoundary("used by '" + NameOf(method) + "'"));
            return;
        }

        FollowResult(invocation, CallbackUse.Converted("converted by '" + NameOf(method) + "'"));
    }

    private void FollowCreation(IObjectCreationOperation creation, IArgumentOperation argument)
    {
        ITypeSymbol? made = creation.Type;
        if (made is INamedTypeSymbol named && NativeTypes.HasNativeLayout(named))
        {
            Follow(creation);
            return;
        }

        if (creation.Constructor is not { } constructor || IsInCompilation(constructor) || !TakesNative(constructor, argument))
        {
            Add(CallbackUse.HandedTo(IsOwner(made), PassedRawTo, "new " + NameOf(made)));
            return;
        }

        FollowResult(creation, CallbackUse.Converted("converted by 'new " + NameOf(made) + "'"));
    }

    // Where a returned native value comes from.
    private void Source(IOperation value)
    {
        if (value.ConstantValue.HasValue)
        {
            Add(CallbackUse.Converted("a constant"));
            return;
        }

        switch (value)
        {
            case IConversionOperation conversion when CarriesRaw(conversion.Operand):
                Source(conversion.Operand);
                return;
            case IConversionOperation conversion:
                Add(CallbackUse.Converted("made from '" + NameOf(conversion.Operand.Type) + "'"));
                return;
            case IParameterReferenceOperation parameter:
                Add(NativeThings.IsRaw(parameter.Type) ? CallbackUse.AtBoundary("the native parameter '" + parameter.Parameter.Name + "'") : CallbackUse.Converted("made from parameter '" + parameter.Parameter.Name + "'"));
                return;
            case ILocalReferenceOperation local:
                SourceLocal(local.Local);
                return;
            case IDefaultValueOperation:
                Add(CallbackUse.Converted("a default value"));
                return;
            case IInvocationOperation invocation:
                SourceCall(invocation);
                return;
            case IFunctionPointerInvocationOperation:
                Add(CallbackUse.AtBoundary("a native function pointer call"));
                return;
            case IMemberReferenceOperation member:
                SourceMember(member);
                return;
            case IConditionalOperation conditional:
                Source(conditional.WhenTrue);
                Source(conditional.WhenFalse ?? conditional.WhenTrue);
                return;
            case ICoalesceOperation coalesce:
                Source(coalesce.Value);
                Source(coalesce.WhenNull);
                return;
            case IBinaryOperation binary:
                SourceParts(new[] { binary.LeftOperand, binary.RightOperand }, "arithmetic on managed values");
                return;
            case IAddressOfOperation:
                Add(CallbackUse.AtBoundary("an address"));
                return;
            case { Kind: OperationKind.None }:
                Add(CallbackUse.AtBoundary(ReadFromNativeMemory));
                return;
            default:
                Add(CallbackUse.NotClassified("returned from a " + value.Kind + Operation));
                return;
        }
    }

    private void SourceMember(IMemberReferenceOperation member)
    {
        if (IsNativeMemory(member.Instance))
        {
            Add(CallbackUse.AtBoundary(ReadFromNativeMemory));
        }
        else if (!IsInCompilation(member.Member))
        {
            SourceParts(new[] { member.Instance }, "made by '" + NameOf(member.Member) + "'");
        }
        else if (member is IFieldReferenceOperation field)
        {
            Add(CallbackUse.HandedTo(insideOwner: false, field.Field.IsStatic ? "taken raw from static slot" : "taken raw from field", NameOf(field.Field)));
        }
        else
        {
            Add(CallbackUse.HandedTo(insideOwner: false, TakenRawFrom + (member is IPropertyReferenceOperation ? " property" : " member"), NameOf(member.Member)));
        }
    }

    // The native parts of a value made from several: each native part is followed; with none, the value was made from
    // managed values at the boundary.
    private void SourceParts(IEnumerable<IOperation?> parts, string otherwise)
    {
        IOperation[] native = parts.OfType<IOperation>().Where(CarriesRaw).ToArray();
        if (native.Length == 0)
        {
            Add(CallbackUse.Converted(otherwise));
        }

        foreach (IOperation part in native)
        {
            Source(part);
        }
    }

    private void SourceCall(IInvocationOperation invocation)
    {
        IMethodSymbol method = invocation.TargetMethod;
        if (NativeInteropUse.IsPInvokeCall(method) || NativeThings.IsNativeCreation(method))
        {
            Add(CallbackUse.AtBoundary("native call '" + NameOf(method) + "'"));
        }
        else if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            Add(CallbackUse.HandedTo(insideOwner: false, TakenRawFrom + " delegate", NameOf(method.ContainingType)));
        }
        else if (IsInCompilation(method))
        {
            Add(CallbackUse.HandedTo(IsOwner(method.ContainingType), TakenRawFrom, NameOf(method)));
        }
        else
        {
            SourceParts(invocation.Arguments.Select(argument => argument.Value).Prepend(invocation.Instance), "made by '" + NameOf(method) + "'");
        }
    }

    private void SourceLocal(ILocalSymbol local)
    {
        if (!_visited.Add(local))
        {
            return;
        }

        int before = _uses.Count;
        foreach (IOperation operation in _body)
        {
            switch (operation)
            {
                case IVariableDeclaratorOperation declarator when SymbolEqualityComparer.Default.Equals(declarator.Symbol, local) && declarator.GetVariableInitializer() is { } initializer:
                    Source(initializer.Value);
                    break;
                case ISimpleAssignmentOperation { Target: ILocalReferenceOperation target } assignment when SymbolEqualityComparer.Default.Equals(target.Local, local):
                    Source(assignment.Value);
                    break;
                case IArgumentOperation { Parameter.RefKind: RefKind.Out, Value: ILocalReferenceOperation target, Parent: IInvocationOperation call }
                    when SymbolEqualityComparer.Default.Equals(target.Local, local):
                    SourceCall(call);
                    break;
            }
        }

        if (_uses.Count == before)
        {
            Add(CallbackUse.NotClassified("local '" + local.Name + "' has no value the check can see"));
        }
    }
}
