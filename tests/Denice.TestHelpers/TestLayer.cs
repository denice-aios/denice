// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// One test's layer on top of production, from <see cref="TestLookup.Begin"/>. What the test registers here is answered
/// first for the test's flow of work; the rest fails by name or falls through to production, as the test chose. Disposing
/// it ends the layer and disposes what it built.
/// </summary>
public sealed class TestLayer : IDisposable
{
    private readonly Layer layer;

    /// <summary>
    /// Initializes a new instance of the <see cref="TestLayer"/> class over the lookup's layer.
    /// </summary>
    /// <param name="layer">The layer <c>Begin</c> pushed.</param>
    internal TestLayer(Layer layer) => this.layer = layer;

    /// <summary>
    /// Fakes a service with one the test made and keeps owning: handed out as it is, never disposed by the layer.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="service">The fake.</param>
    /// <returns>This layer, to fake the next service.</returns>
    public TestLayer Use<T>(T service)
        where T : class
    {
        layer.Use(service);
        return this;
    }

    /// <summary>
    /// Fakes a service with one the layer makes once, on first use, and disposes when the test ends.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="make">Makes the fake; it may get other services.</param>
    /// <returns>This layer, to fake the next service.</returns>
    public TestLayer Shared<T>(Func<Resolver, T> make)
        where T : class
    {
        layer.Shared(make);
        return this;
    }

    /// <summary>
    /// Fakes a service with a new one on every Get.
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="make">Makes each fake; it may get other services.</param>
    /// <returns>This layer, to fake the next service.</returns>
    public TestLayer Each<T>(Func<Resolver, T> make)
        where T : class
    {
        layer.Each(make);
        return this;
    }

    /// <summary>
    /// Fakes a service with a wrapper around the real one the layer below answers (Tim: "use-wrap", one test-only call).
    /// </summary>
    /// <typeparam name="T">The service type.</typeparam>
    /// <param name="wrap">Builds the wrapper around the real service.</param>
    /// <returns>This layer, to fake the next service.</returns>
    public TestLayer Wrap<T>(Func<T, T> wrap)
        where T : class
    {
        layer.Wrap(wrap);
        return this;
    }

    /// <summary>
    /// Registers a whole assembly's services on this layer by running its <c>Register</c> method against the layer, so a
    /// test runs that assembly's own registrations (for example
    /// <c>t.Register(Denice.CrossPlatform.MacOS.Diagnostics.Registration.Register)</c> from a test the assembly shows its
    /// internals to).
    /// </summary>
    /// <param name="register">The assembly's <c>Register</c> method.</param>
    /// <returns>This layer, to fake the next service.</returns>
    public TestLayer Register(Action<Registrar> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        register(layer);
        return this;
    }

    /// <summary>
    /// Fakes the file system with a copy-on-write overlay over the real one below: reads fall through to the real disk,
    /// and every write, delete and link stays in memory, so the real disk is never changed.
    /// </summary>
    /// <returns>The overlay, to make paths fail or to simulate platform behavior.</returns>
    public FileSystemOverlay SimulateFileSystem() =>
        Overlay(FileSystemOverlay.Over(
            layer.FromBelow<IFileReader>(), layer.FromBelow<IDirectoryEnumerator>(), layer.FromBelow<IPlatformFileSystem>()));

    /// <summary>
    /// Fakes the file system with an empty one held in memory, with the real host's temp root and case rule.
    /// </summary>
    /// <returns>The overlay, to make paths fail or to simulate platform behavior.</returns>
    public FileSystemOverlay FakeFileSystem() => Overlay(FileSystemOverlay.Empty());

    /// <summary>
    /// Ends the layer: the test's flow of work returns to the layer below, and everything the layer built is disposed.
    /// </summary>
    public void Dispose() => ServiceLookup.Process.End(layer);

    private FileSystemOverlay Overlay(FileSystemOverlay overlay)
    {
        overlay.Register(this);
        return overlay;
    }
}
