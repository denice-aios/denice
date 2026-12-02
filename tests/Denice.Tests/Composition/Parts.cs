// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;

namespace Denice.Tests.Composition;

/// <summary>
/// Small services the lookup tests register: a dependency, a consumer of it, and a top service that needs the consumer,
/// so a chain of three can be built, faked at any level, and broken at any level.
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
