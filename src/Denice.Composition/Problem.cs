// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Denice.Composition;

/// <summary>
/// Writes each problem the lookup reports, in one shape: <c>IService: what is wrong (needed by IConsumer &lt;- ...)</c>.
/// The chain is the services being built when the problem was found, outermost first; the message lists the nearest
/// consumer first.
/// </summary>
internal static class Problem
{
    /// <summary>
    /// A service, or the items of a type, asked for from a layer that has ended: production ends when the app shuts down,
    /// and an ended layer hands out and builds nothing, so a thread still running then fails here, by name.
    /// </summary>
    /// <param name="type">The service, or the type of the items, asked for.</param>
    /// <returns>The exception naming it.</returns>
    internal static InvalidOperationException Ended(Type type) =>
        new(About(type, "asked for after its layer ended (production ends when the app shuts down); an ended layer hands out and builds nothing"));

    /// <summary>
    /// A service nobody registered.
    /// </summary>
    /// <param name="type">The service asked for.</param>
    /// <param name="chain">The services being built when it was asked for, outermost first.</param>
    /// <returns>The exception naming it.</returns>
    internal static ServiceRegistrationException NotRegistered(Type type, IReadOnlyList<Type> chain) =>
        new(Text(type, "not registered", chain));

    /// <summary>
    /// A service a test did not fake, asked for in a test that fails what it did not fake.
    /// </summary>
    /// <param name="type">The service asked for.</param>
    /// <param name="chain">The services being built when it was asked for, outermost first.</param>
    /// <returns>The exception naming it.</returns>
    internal static ServiceRegistrationException NotFaked(Type type, IReadOnlyList<Type> chain) =>
        new(Text(type, "not faked, and this test fails what it does not fake", chain));

    /// <summary>
    /// A service that needs itself, directly or through others.
    /// </summary>
    /// <param name="type">The service asked for a second time.</param>
    /// <param name="chain">The services being built, outermost first; it holds <paramref name="type"/>.</param>
    /// <returns>The exception naming the cycle.</returns>
    internal static ServiceRegistrationException Cycle(Type type, IReadOnlyList<Type> chain)
    {
        IEnumerable<Type> loop = chain.Skip(IndexOf(chain, type)).Append(type);
        return new(TypeName.Of(type) + ": cycle " + string.Join(" -> ", loop.Select(TypeName.Of)));
    }

    /// <summary>
    /// A factory that returned null.
    /// </summary>
    /// <param name="type">The service the factory builds.</param>
    /// <param name="chain">The services that needed it, outermost first.</param>
    /// <returns>The exception naming it.</returns>
    internal static ServiceRegistrationException ReturnedNull(Type type, IReadOnlyList<Type> chain) =>
        new(Text(type, "its factory returned null", chain));

    /// <summary>
    /// A factory that threw.
    /// </summary>
    /// <param name="type">The service the factory builds.</param>
    /// <param name="chain">The services that needed it, outermost first.</param>
    /// <param name="cause">What the factory threw.</param>
    /// <returns>The exception naming it, with the cause as its inner exception.</returns>
    internal static ServiceRegistrationException Failed(Type type, IReadOnlyList<Type> chain, Exception cause) =>
        new(Text(type, "its factory threw " + cause.GetType().Name + ": " + cause.Message, chain), cause);

    /// <summary>
    /// The text of a problem found while nothing is being built for it (no chain), such as a type registered twice.
    /// </summary>
    /// <param name="type">The service type.</param>
    /// <param name="what">What is wrong.</param>
    /// <returns>The problem text.</returns>
    internal static string About(Type type, string what) => Text(type, what, []);

    private static string Text(Type type, string what, IReadOnlyList<Type> chain) =>
        TypeName.Of(type) + ": " + what + (chain.Count == 0
            ? string.Empty
            : " (needed by " + string.Join(" <- ", chain.Reverse().Select(TypeName.Of)) + ")");

    private static int IndexOf(IReadOnlyList<Type> chain, Type type)
    {
        int index = 0;
        while (chain[index] != type)
        {
            index++;
        }

        return index;
    }
}
