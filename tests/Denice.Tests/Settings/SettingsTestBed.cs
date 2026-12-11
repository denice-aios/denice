// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;

namespace Denice.Tests.Settings;

/// <summary>
/// One settings test's layer: production's settings services and providers unchanged, the sample settings registered on
/// the layer, a fresh home folder (also LOCALAPPDATA, so the same test runs on Windows) that exists only in memory, a fake
/// clock, and a recorded console.
/// </summary>
internal sealed class SettingsTestBed : IDisposable
{
    /// <summary>When every test's clock starts.</summary>
    internal static readonly DateTimeOffset Start = new(2026, 11, 16, 9, 30, 0, TimeSpan.Zero);

    private SettingsTestBed(TestLayer layer, string home)
    {
        Layer = layer;
        Home = home;
    }

    /// <summary>Gets the settings file's path for the current test.</summary>
    internal static string FilePath => Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "settings.yaml");

    /// <summary>Gets the history folder's path for the current test.</summary>
    internal static string HistoryFolder => Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, "settings-history");

    /// <summary>Gets the test's layer.</summary>
    internal TestLayer Layer { get; }

    /// <summary>Gets the test's home folder.</summary>
    internal string Home { get; }

    /// <summary>Gets the test's clock.</summary>
    internal FakeTimeProvider Clock { get; } = new(Start);

    /// <summary>Gets the test's console.</summary>
    internal RecordingConsole Console { get; } = new();

    /// <inheritdoc />
    public void Dispose() => Layer.Dispose();

    /// <summary>Begins the test's layer.</summary>
    /// <param name="home">The home folder to use, or <see langword="null"/> for a fresh one.</param>
    /// <param name="prepare">Fakes the test adds to its layer before anything on it is used.</param>
    /// <returns>The test bed; dispose it when the test ends.</returns>
    internal static SettingsTestBed Begin(string? home = null, Action<TestLayer>? prepare = null)
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        prepare?.Invoke(t);
        home ??= ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-settings-");
        var bed = new SettingsTestBed(t, home);
        t.Use<IEnvironment>(FakeEnvironment.Create(
                home: home,
                variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = home }))
            .Use<TimeProvider>(bed.Clock)
            .Use(bed.Console.Console);
        foreach (Setting setting in SampleSettings.All)
        {
            t.Add(setting);
        }

        return bed;
    }

    /// <summary>Reads the settings file.</summary>
    /// <returns>Its text.</returns>
    internal static string Read() => ServiceLookup.Get<IFileReader>().ReadAllText(FilePath);

    /// <summary>Writes the settings file by hand.</summary>
    /// <param name="text">Its text.</param>
    internal static void Write(string text)
    {
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(Path.GetDirectoryName(FilePath)!);
        ServiceLookup.Get<IFileWriter>().WriteAllText(FilePath, text);
    }

    /// <summary>Lists the saved copies' paths, oldest first.</summary>
    /// <returns>The paths.</returns>
    internal static List<string> Copies() =>
        ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(HistoryFolder)
            ? [.. ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(HistoryFolder).Select(child => child.FullPath).Order(StringComparer.Ordinal)]
            : [];
}
