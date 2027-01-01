// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// The one way a test changes what the code under test gets from the service lookup: <see cref="Begin(Unfaked)"/> puts a test
/// layer on top of production for the test's flow of work, the test fakes services on it (<see cref="TestLayer.Use{T}"/>,
/// <see cref="TestLayer.Shared{T}"/>, <see cref="TestLayer.Wrap{T}"/>), and disposing it puts everything back. Code under
/// test calls <c>ServiceLookup.Get</c> at the point of use, so it sees the fakes on its next call (Tim: "never store a
/// service. Only ever call Get and then use it ... That way we can swap a change at any time"). The decision named it
/// <c>Testing</c>; CA1724 refuses that name because it is also the namespace <c>Microsoft.Extensions.Time.Testing</c> the
/// fake clock comes from, so it is <c>TestLookup</c>.
/// </summary>
public static class TestLookup
{
    /// <summary>The per-user data folder's name under the home folder in a test process; it exists only in memory.</summary>
    public const string UserDataFolderName = ".denice-test-process-user-data";

    // The test run's settings.yaml: comments only, so every setting has its shipped default.
    private const string RunSettingsText =
        "# The settings for this test run: none set, so every setting has its shipped default.\n";

    private static readonly Lazy<string> TestRunHome = new(MakeRunHome, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Begins a test layer for this test's flow of work. Production starts for the test process on the first call, with
    /// the same registrations the app runs.
    /// </summary>
    /// <param name="unfaked">What a service the test does not fake is: a failure by name, or production's.</param>
    /// <returns>The test layer; dispose it when the test ends.</returns>
    public static TestLayer Begin(Unfaked unfaked)
    {
        StartProduction();
        return new TestLayer(ServiceLookup.Process.Begin(fallsThrough: unfaked == Unfaked.Production)).WithTestSettings();
    }

    /// <summary>
    /// Begins a test layer for this test's flow of work, on top of production, whose settings manager is a standalone one
    /// the test made (a test of declaring settings, or of saving through the real Local provider over the test's own
    /// storage), handed out as both <see cref="ISettings"/> and <see cref="ISettingsManager"/>. The layer has no Test
    /// provider, so <see cref="TestLayer.Settings"/> is not available on it; every other service is production's.
    /// </summary>
    /// <param name="settings">The standalone settings manager, which the test keeps owning.</param>
    /// <returns>The test layer; dispose it when the test ends.</returns>
    public static TestLayer Begin(ISettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        StartProduction();
        return new TestLayer(ServiceLookup.Process.Begin(fallsThrough: true)).WithSettings(settings);
    }

    /// <summary>
    /// Declares test-only settings on production's settings manager, the base manager every test layer reads through to,
    /// before the test's layer makes its own manager from the base manager's declarations. Declaring the same objects
    /// again changes nothing.
    /// </summary>
    /// <param name="declarations">The settings.</param>
    public static void DeclareSettings(IReadOnlyList<Setting> declarations)
    {
        StartProduction();
        ServiceLookup.Process.Production<ISettingsManager>().DeclareSettings(declarations);
    }

    /// <summary>
    /// Begins a test layer for the whole test process: what it fakes is seen by every flow of work in no test layer of its
    /// own, including threads the operating system starts (a native audio or render callback), which a
    /// <see cref="Begin(Unfaked)"/> layer cannot reach. One at a time, so only a process that runs one scenario uses it (a fixture
    /// child process). Like <see cref="BeginReal"/> it sits directly on production (a fixture runs the real platform and
    /// hands real paths to native code), and its per-user data folder is in the test run's home (<see cref="RunHome"/>).
    /// </summary>
    /// <param name="unfaked">What a service the test does not fake is: a failure by name, or production's.</param>
    /// <returns>The test layer; dispose it when the scenario ends.</returns>
    public static TestLayer BeginForProcess(Unfaked unfaked) => BeginForProcess(unfaked, home: null);

    /// <summary>
    /// Begins a test layer for the whole process (<see cref="BeginForProcess(Unfaked)"/>) with a kept folder as the test
    /// run's home (<see cref="RunHome"/>), instead of a temp one: what the scenario writes to the per-user data folder (the
    /// browser's cache and chromium.log) stays with its evidence and is never removed at exit. A fixture child's home is its
    /// scenario's folder in its fixture output folder; a browser-audio proof pass's is in its output folder. The process
    /// makes no temp home of its own.
    /// </summary>
    /// <param name="unfaked">What a service the test does not fake is: a failure by name, or production's.</param>
    /// <param name="home">The kept home folder, made when it does not exist; null for the temp test-run home.</param>
    /// <returns>The test layer; dispose it when the scenario ends.</returns>
    public static TestLayer BeginForProcess(Unfaked unfaked, string? home)
    {
        StartLookup();
        string folder = home is null ? TestRunHome.Value : PrepareHome(home);
        return new TestLayer(ServiceLookup.Process.BeginForProcess(fallsThrough: unfaked == Unfaked.Production)).InHome(folder).WithTestSettings();
    }

    /// <summary>
    /// Begins a test layer for this test's flow of work directly on production, below the test process's own layer: the
    /// real platform and the real file system (real-platform-tests; Tim approved 2026-12-09), with the per-user data folder in
    /// the test run's home (<see cref="RunHome"/>), so the settings providers work as in production on the test run's
    /// files, never the developer's. For a test of the real platform itself, or one that hands real paths to native code.
    /// </summary>
    /// <returns>The test layer; dispose it when the test ends.</returns>
    public static TestLayer BeginReal()
    {
        StartProduction();
        return new TestLayer(ServiceLookup.Process.BeginReal()).InHome(TestRunHome.Value).WithTestSettings();
    }

    /// <summary>
    /// Gets the test run's home: one folder on the real disk this test process makes at its start (test-run-home; Tim
    /// approved 2026-12-10) and removes when it ends. A fixture child process's home is instead a kept folder in its fixture
    /// output folder (<see cref="BeginForProcess(Unfaked, string)"/>). Real layers point the per-user data folder into it,
    /// where a settings.yaml with comments and no values waits, so every setting has its shipped default and a changed
    /// default reaches every test.
    /// </summary>
    /// <returns>The test run's home folder.</returns>
    public static string RunHome()
    {
        StartProduction();
        return TestRunHome.Value;
    }

    /// <summary>
    /// Starts production for this test process, once, with the app's own top registration method, and the test process's
    /// own layer on top of it: its file system is simulated over the real one (reads fall through, writes stay in memory),
    /// with the per-user data folder at <see cref="UserDataFolderName"/> under the home folder, a folder that exists only in
    /// memory. So no test reads or writes the real Denice folder, and its settings.yaml is never the developer's. A test
    /// that fakes its own home or file system keeps its own.
    /// </summary>
    internal static void StartProduction()
    {
        StartLookup();
        _ = TestRunHome.Value;
    }

    /// <summary>
    /// Starts production for this test process, once, as <see cref="StartProduction"/> does, without making the test run's
    /// home: for a fixture child process, whose home is its fixture output folder, and for reading the real host. The
    /// features' settings are declared on production's settings manager, as the app declares them before its command runs.
    /// </summary>
    internal static void StartLookup()
    {
        ServiceLookup.Process.StartForTests(
            Denice.Runtime.Registration.Register,
            layer => new TestLayer(layer).SimulateFileSystem().SimulateUserDataFolder(new UserDataFolder(null, UserDataFolderName)));
        Denice.Runtime.RuntimeSettings.DeclareSettings(ServiceLookup.Process.Production<ISettingsManager>());
    }

    /// <summary>
    /// Points this real layer's per-user data folder into the test process's home: the home folder and the one variable the
    /// platform's user data folder is built from answer the home; everything else is the real environment.
    /// </summary>
    /// <param name="layer">The real layer.</param>
    /// <param name="home">The test process's home.</param>
    /// <returns>The layer.</returns>
    private static TestLayer InHome(this TestLayer layer, string home)
    {
        string? variable = ServiceLookup.Process.Production<IPlatformFileSystem>().UserDataFolder.EnvironmentVariable;
        return layer.Wrap<IEnvironment>(real => RunHomeEnvironment.Create(real, home, variable));
    }

    // Makes the test run's home in a temp folder on the real disk (PrepareHome) and removes it when the process ends.
    private static string MakeRunHome()
    {
        string home = PrepareHome(ServiceLookup.Process.Production<IDirectoryWriter>().CreateTempSubdirectory("denice-test-run-"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ServiceLookup.Process.Production<IDirectoryWriter>().DeleteDirectory(home, recursive: true);
        return home;
    }

    // Makes the per-user data folder in the home, with its settings.yaml holding comments only. The home folder and the
    // user data folder's variable both answer this home, so the folder is the platform's relative path inside it.
    private static string PrepareHome(string home)
    {
        string folder = Path.Combine(home, ServiceLookup.Process.Production<IPlatformFileSystem>().UserDataFolder.RelativePath);
        ServiceLookup.Process.Production<IDirectoryWriter>().CreateDirectory(folder);
        ServiceLookup.Process.Production<IFileWriter>().WriteAllText(Path.Combine(folder, "settings.yaml"), RunSettingsText);
        return home;
    }
}
