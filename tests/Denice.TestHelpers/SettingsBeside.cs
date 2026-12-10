// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// The base of the settings services a test layer that fails what it does not fake hands out (Tim: "Core services must
/// be setup"): each call runs production's own settings service on the layer beside the test layer
/// (<see cref="Lookup.Beside"/>), which falls through to production and holds the test layer's one test settings
/// provider. So the settings, their providers and what the providers read come from production, with the test's
/// instructions on top, while every other service the test does not fake still fails by name on the test layer.
/// </summary>
internal abstract class SettingsBeside
{
    private readonly Layer beside;

    /// <summary>Initializes a new instance of the <see cref="SettingsBeside"/> class.</summary>
    /// <param name="beside">The layer beside the test layer, holding its test settings provider.</param>
    protected SettingsBeside(Layer beside) => this.beside = beside;

    /// <summary>Runs work on the layer beside the test layer.</summary>
    /// <typeparam name="T">What the work returns.</typeparam>
    /// <param name="work">The work: a call on production's settings service.</param>
    /// <returns>What the work returned.</returns>
    protected T Beside<T>(Func<T> work) => ServiceLookup.Process.Within(beside, work);

    /// <summary>Runs work that returns nothing on the layer beside the test layer.</summary>
    /// <param name="work">The work: a call on production's settings service.</param>
    protected void Beside(Action work) => _ = Beside(() =>
    {
        work();
        return true;
    });
}
