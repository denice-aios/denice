// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;

namespace Denice.TestHelpers;

/// <summary>
/// One test's layer on top of production, from <see cref="TestLookup.Begin"/>. What the test registers here is answered
/// first for the test's flow of work; the rest fails by name or falls through to production, as the test chose. Disposing
/// it ends the layer and disposes what it built.
/// </summary>
public sealed class TestLayer : IDisposable
{
    private const string TestProviderName = "test";

    private readonly Layer layer;
    private TestSettings? settings;
    private Layer? beside;

    /// <summary>
    /// Initializes a new instance of the <see cref="TestLayer"/> class over the lookup's layer.
    /// </summary>
    /// <param name="layer">The layer <c>Begin</c> pushed.</param>
    internal TestLayer(Layer layer) => this.layer = layer;

    /// <summary>
    /// Adds one item of a type that has many on this layer, with the same <see cref="Registrar.Add{T}"/> production uses:
    /// <c>ServiceLookup.All</c> hands out production's items, then this layer's on top.
    /// </summary>
    /// <typeparam name="T">The type the item is handed out as.</typeparam>
    /// <param name="item">The item.</param>
    /// <returns>This layer, to fake the next service.</returns>
    public TestLayer Add<T>(T item)
        where T : class
    {
        // On a layer that fails what it does not fake, the settings code runs beside it, so a setting, a settings provider
        // or a settings listener goes where that code sees it.
        (beside is not null && item is Setting or ISettingsProvider or ISettingsListener ? beside : layer).Add(item);
        return this;
    }

    /// <summary>
    /// Gives this layer's one test settings provider instructions: override a setting, halt it, or pass it through
    /// (<c>t.Settings(s =&gt; s.Override(WebEngineSettings.GpuProcess, GpuProcess.InProcess).Halt(RecordingSettings.Size))</c>).
    /// Every setting the test does not name passes through.
    /// </summary>
    /// <param name="instruct">Gives the provider its instructions.</param>
    /// <returns>This layer, to fake the next service.</returns>
    public TestLayer Settings(Action<TestSettings> instruct)
    {
        ArgumentNullException.ThrowIfNull(instruct);
        instruct(settings ?? throw new InvalidOperationException(
            "This layer has no test settings provider: begin it with TestLookup.Begin, BeginForProcess or BeginReal."));
        return this;
    }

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
    public void Dispose()
    {
        ServiceLookup.Process.End(layer);
        if (beside is not null)
        {
            ServiceLookup.Process.End(beside);
        }
    }

    /// <summary>
    /// Puts this layer's one empty test settings provider on top of the providers below, so every setting the test does not
    /// name passes through. Its id is <c>test</c>, numbered when a test layer below already has one. On a layer that fails
    /// what it does not fake, the settings services are still production's (Tim: "Core services must be setup"): the
    /// provider goes on a layer beside this one that falls through to production, and this layer hands out
    /// <see cref="ISettings"/>, <see cref="ISettingsCatalog"/>, <see cref="ISettingsChanges"/> and
    /// <see cref="ICommandLineSettings"/> that run production's there. Every other service it does not fake still fails by
    /// name.
    /// </summary>
    /// <returns>This layer.</returns>
    internal TestLayer WithTestSettings()
    {
        Layer holder = layer;
        if (!layer.FallsThrough)
        {
            beside = ServiceLookup.Process.Beside(layer);
            holder = beside;
            layer.Use<ISettings>(new BesideSettings(beside));
            layer.Use<ISettingsCatalog>(new BesideSettingsCatalog(beside));
            layer.Use<ISettingsChanges>(new BesideSettingsChanges(beside));
            layer.Use<ICommandLineSettings>(new BesideCommandLineSettings(beside));
        }

        int below = holder.All(typeof(ISettingsProvider)).Count(provider => ((ISettingsProvider)provider).Id.Value.StartsWith(TestProviderName, StringComparison.Ordinal));
        var id = new SettingsProviderId(below == 0 ? TestProviderName : $"{TestProviderName} {below + 1}");
        settings = new TestSettings(id);
        holder.Add(TestSettingsProvider.Create(id, settings));
        return this;
    }

    private FileSystemOverlay Overlay(FileSystemOverlay overlay)
    {
        overlay.Register(this);
        return overlay;
    }
}
