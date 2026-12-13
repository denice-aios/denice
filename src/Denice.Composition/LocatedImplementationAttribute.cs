// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// Publishes one class an assembly's lookup makes as a service: the class a <see cref="Registrar.Shared{T}"/> or
/// <see cref="Registrar.Each{T}"/> factory constructs with <c>new</c> as its result, since that object is the service.
/// The build writes it (the Denice analyzers' located generator); it is never written by hand. The service rules read it
/// to know what a service is.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class LocatedImplementationAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LocatedImplementationAttribute"/> class.
    /// </summary>
    /// <param name="type">The class the factory makes.</param>
    public LocatedImplementationAttribute(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Type = type;
    }

    /// <summary>
    /// Gets the class the factory makes.
    /// </summary>
    public Type Type { get; }
}
