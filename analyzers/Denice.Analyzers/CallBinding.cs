// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// What a followed call (DN0109) hands the called body: the caller's state, the arguments bound to the parameters, and
/// the instance.
/// </summary>
internal sealed class CallBinding
{
    /// <summary>Initializes a new instance of the <see cref="CallBinding"/> class.</summary>
    /// <param name="state">The caller's state at the call.</param>
    /// <param name="arguments">The arguments bound to the parameters.</param>
    /// <param name="instance">The instance, if any.</param>
    public CallBinding(OwnershipState state, IReadOnlyDictionary<IParameterSymbol, CallArgument> arguments, CallInstance? instance)
    {
        State = state;
        Arguments = arguments;
        Instance = instance;
    }

    /// <summary>Gets the caller's state at the call.</summary>
    public OwnershipState State { get; }

    /// <summary>Gets the arguments bound to the parameters.</summary>
    public IReadOnlyDictionary<IParameterSymbol, CallArgument> Arguments { get; }

    /// <summary>Gets the instance, if any.</summary>
    public CallInstance? Instance { get; }
}
