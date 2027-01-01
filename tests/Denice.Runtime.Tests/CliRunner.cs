// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Settings;
using Denice.TestHelpers;

namespace Denice.Runtime.Tests;

/// <summary>
/// Runs the CLI through the internal <c>Program.Run()</c> seam on a test layer with the real production services except
/// the console, which is recorded, so a test reads exactly what a command printed and its exit code. The layer sits on
/// the test's own, so what the test faked stays faked.
/// </summary>
internal static class CliRunner
{
    /// <summary>
    /// Invokes the CLI with the given arguments and empty standard input.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The captured exit code and console output.</returns>
    public static CliResult Run(params string[] args) => Run(null, args);

    /// <summary>
    /// Invokes the CLI with the given arguments in a fake environment whose home directory — and <c>LOCALAPPDATA</c>, so
    /// the per-user Denice folder is inside it on every OS — is <paramref name="home"/>, never the real user folder.
    /// </summary>
    /// <param name="home">The temporary folder that stands in for the user's home.</param>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The captured exit code and console output.</returns>
    public static CliResult RunInHome(string home, params string[] args) => Run(HomeEnvironment(home), args);

    /// <summary>
    /// Makes a fake environment whose home directory, and <c>LOCALAPPDATA</c>, is <paramref name="home"/>, so the per-user
    /// Denice folder is inside it on every OS.
    /// </summary>
    /// <param name="home">The temporary folder that stands in for the user's home.</param>
    /// <returns>The environment.</returns>
    public static IEnvironment HomeEnvironment(string home) =>
        FakeEnvironment.Create(
            home: home,
            variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = home });

    /// <summary>
    /// Invokes the CLI as a new Denice process in <paramref name="home"/> would run: on a layer whose settings manager is a
    /// new production one (the settings file, then the declared defaults) with the given settings declared first, so what a
    /// command saves is in that home's settings file, and the next run reads it from there.
    /// </summary>
    /// <param name="home">The temporary folder that stands in for the user's home.</param>
    /// <param name="declarations">Settings the test declares before the run's own.</param>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The captured exit code and console output.</returns>
    public static CliResult RunAsNewProcess(string home, IReadOnlyList<Setting> declarations, params string[] args)
    {
        ISettings settings = new SettingsManager();
        ((ISettingsManager)settings).DeclareSettings(declarations);
        var recorder = new RecordingConsole(string.Empty);
        using TestLayer t = TestLookup.Begin(settings).Use(recorder.Console).Use(HomeEnvironment(home));
        int exitCode = new Program(args).Run().GetAwaiter().GetResult();
        return new CliResult(exitCode, recorder.Output, recorder.Error);
    }

    private static CliResult Run(IEnvironment? environment, string[] args)
    {
        var recorder = new RecordingConsole(string.Empty);
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use(recorder.Console);
        if (environment is not null)
        {
            t.Use(environment);
        }

        int exitCode = new Program(args).Run().GetAwaiter().GetResult();
        return new CliResult(exitCode, recorder.Output, recorder.Error);
    }
}
