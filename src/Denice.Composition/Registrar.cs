// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Composition;

/// <summary>
/// Registers services. Two lifetimes, nothing else. Each assembly's one <c>Register</c> method receives it and says how
/// to build each service it owns. It is an abstract class whose constructor only this assembly can call, so nothing
/// outside the lookup can implement it.
/// </summary>
public abstract class Registrar
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Registrar"/> class. Only the lookup's own classes derive from it.
    /// </summary>
    private protected Registrar()
    {
    }

    /// <summary>
    /// Registers a service that is made once, then reused.
    /// </summary>
    /// <typeparam name="T">The service type the lookup hands out.</typeparam>
    /// <param name="make">Builds the service; it asks for what it needs through the resolver it is given.</param>
    public void Shared<T>(Func<Resolver, T> make)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(make);
        Add(typeof(T), make, isShared: true);
    }

    /// <summary>
    /// Registers a service that is made new on every request.
    /// </summary>
    /// <typeparam name="T">The service type the lookup hands out.</typeparam>
    /// <param name="make">Builds the service; it asks for what it needs through the resolver it is given.</param>
    public void Each<T>(Func<Resolver, T> make)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(make);
        Add(typeof(T), make, isShared: false);
    }

    /// <summary>
    /// Adds one item of a type that has many, such as each setting or each settings provider. The items of a type are
    /// handed out together by <see cref="Resolver.All{T}"/>, in the order they were added: production's first, then each
    /// test layer's on top. Like every registration, it is allowed only while registering.
    /// </summary>
    /// <typeparam name="T">The type the item is handed out as.</typeparam>
    /// <param name="item">The item, already made.</param>
    public void Add<T>(T item)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(item);
        AddItem(typeof(T), item);
    }

    /// <summary>
    /// Records one item of a type that has many.
    /// </summary>
    /// <param name="type">The type the item is handed out as.</param>
    /// <param name="item">The item.</param>
    protected abstract void AddItem(Type type, object item);

    /// <summary>
    /// Records one registration.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <param name="make">Builds the service.</param>
    /// <param name="isShared">Whether it is made once (<see cref="Shared{T}"/>) rather than on every request.</param>
    protected abstract void Add(Type type, Func<Resolver, object> make, bool isShared);
}
