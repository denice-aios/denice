// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// Publishes one type an assembly locates: the <c>T</c> of a <see cref="Registrar.Shared{T}"/> or
/// <see cref="Registrar.Each{T}"/> call in that assembly. The build writes it (the Denice analyzers' located generator);
/// it is never written by hand. The service rules read it to know what a service is.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class LocatedAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LocatedAttribute"/> class.
    /// </summary>
    /// <param name="type">The type the lookup hands out.</param>
    public LocatedAttribute(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Type = type;
    }

    /// <summary>
    /// Gets the type the lookup hands out.
    /// </summary>
    public Type Type { get; }
}
