// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Denice.Composition;
using Denice.TestHelpers;

namespace Denice.Tests.Composition;

/// <summary>
/// Small services the lookup tests register: a dependency, a consumer of it, and a top service that needs the consumer,
/// so a chain of three can be built, faked at any level, and broken at any level. Also the two ways these tests reach the
/// lookup, as Landorphan's tests do: the container behaviours on an isolated layer (<see cref="Production"/>,
/// <see cref="Answer{T}"/>), and the one real locator, through its test-layer side (<see cref="Locator"/>).
/// </summary>
internal static class Parts
{
    internal interface IDep
    {
        string Name { get; }
    }

    internal interface IConsumer
    {
        IDep Dep { get; }
    }

    internal interface ITop
    {
        IConsumer Consumer { get; }
    }

    /// <summary>
    /// Starts the process's production for tests, as every test does through <see cref="TestLookup"/>, and gets the one
    /// real locator's test-layer side.
    /// </summary>
    /// <returns>The process's locator, as its test layers.</returns>
    internal static ITestLayers Locator()
    {
        TestLookup.Begin(Unfaked.Production).Dispose();
        return ServiceLookup.Process;
    }

    /// <summary>
    /// Starts an isolated production layer (<see cref="Layer.TestHookCreateIsolatedLayer()"/>) as the app starts the
    /// locator's (<see cref="Layer.Start"/>): runs <paramref name="register"/> on it, locks it, and runs the startup check.
    /// </summary>
    /// <param name="register">The registrations.</param>
    /// <returns>The isolated production layer.</returns>
    internal static Layer Production(Action<Registrar> register)
    {
        Layer layer = Layer.TestHookCreateIsolatedLayer();
        layer.Start(register);
        return layer;
    }

    /// <summary>
    /// Gets a service from an isolated layer, as the locator answers a request that starts at that layer.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="start">The layer the request starts at.</param>
    /// <returns>The service.</returns>
    internal static T Answer<T>(Layer start)
        where T : class => (T)new Resolution(start).Answer(typeof(T));

    /// <summary>
    /// Gets the names of the given dependencies, in order.
    /// </summary>
    /// <param name="deps">The dependencies.</param>
    /// <returns>Their names.</returns>
    internal static List<string> Names(IEnumerable<IDep> deps) => [.. deps.Select(dep => dep.Name)];

    internal sealed class Dep(string name) : IDep
    {
        public string Name => name;
    }

    internal sealed class Consumer(IDep dep) : IConsumer
    {
        public IDep Dep => dep;
    }

    internal sealed class Top(IConsumer consumer) : ITop
    {
        public IConsumer Consumer => consumer;
    }

    /// <summary>
    /// A dependency that counts how often it was disposed.
    /// </summary>
    internal sealed class DisposableDep : IDep, IDisposable
    {
        private int disposals;

        public string Name => "disposable";

        public int Disposals => Volatile.Read(ref disposals);

        public void Dispose() => Interlocked.Increment(ref disposals);
    }

    /// <summary>
    /// Counts how often a factory ran.
    /// </summary>
    internal sealed class Counter
    {
        private int count;

        public int Count => Volatile.Read(ref count);

        public T Made<T>(T made)
        {
            Interlocked.Increment(ref count);
            return made;
        }
    }
}
