// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// A body a call through a delegate or to a local function reaches (DN0109): a method with the instance it is bound
/// to, a local function, or a lambda, resolved from the operation that made the delegate, as CA2000 resolves it.
/// </summary>
internal sealed class CallTarget
{
    /// <summary>Initializes a new instance of the <see cref="CallTarget"/> class.</summary>
    /// <param name="method">The method or local function, or the lambda's symbol.</param>
    /// <param name="instance">The instance a method is bound to, if any.</param>
    /// <param name="lambda">The lambda, if the target is one.</param>
    public CallTarget(IMethodSymbol method, IOperation? instance, IFlowAnonymousFunctionOperation? lambda)
    {
        Method = method;
        Instance = instance;
        Lambda = lambda;
    }

    /// <summary>Gets the method or local function, or the lambda's symbol.</summary>
    public IMethodSymbol Method { get; }

    /// <summary>Gets the instance a method is bound to, if any.</summary>
    public IOperation? Instance { get; }

    /// <summary>Gets the lambda, if the target is one.</summary>
    public IFlowAnonymousFunctionOperation? Lambda { get; }

    /// <summary>Resolves the body a delegate made by an operation calls, or returns null when it cannot be known.</summary>
    /// <param name="creation">The operation that made the delegate.</param>
    /// <returns>The target, or null.</returns>
    public static CallTarget? Of(IOperation? creation) => creation switch
    {
        ILocalFunctionOperation localFunction => new CallTarget(localFunction.Symbol, null, null),
        IMethodReferenceOperation reference => new CallTarget(reference.Method, reference.Instance, null),
        IDelegateCreationOperation { Target: IFlowAnonymousFunctionOperation lambda } => new CallTarget(lambda.Symbol, null, lambda),
        IDelegateCreationOperation { Target: IMethodReferenceOperation reference } => new CallTarget(reference.Method, reference.Instance, null),
        _ => null,
    };
}
