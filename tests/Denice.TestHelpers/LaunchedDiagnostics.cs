// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using Denice.Engine.Messages;
using Denice.Runtime;
using Denice.Scripting.Run;

namespace Denice.TestHelpers;

/// <summary>
/// A native test fixture's Diagnostics run through the launch's own run code (Denice.Runtime's <c>DiagnosticsLaunch</c>, a
/// <c>--run.diagnosticsScript</c> launch): the run's screen channel made as a <c>gui</c> run makes it, Diagnostics' display
/// opened on it, and the fixture's built script started once at the boot show's thump with the cards' facts sent first and
/// each snapshot drawn by the runner; a run that fails before it is a script run asks for the normal shutdown, and once the
/// desktop has returned <see cref="Finish"/> ends it within the launch's limit and writes its result lines. The fixture
/// keeps only what is its own: the script's action list and the execution it runs as.
/// </summary>
public sealed class LaunchedDiagnostics : IDisposable
{
    private readonly DiagnosticsLaunch _launch;

    /// <summary>Initializes a new instance of the <see cref="LaunchedDiagnostics"/> class, shown on a new screen channel.</summary>
    /// <param name="channelLines">Writes the screen channel's lines.</param>
    /// <param name="program">Runs the fixture's built script on the calling thread, each snapshot to the first argument.</param>
    public LaunchedDiagnostics(Action<string> channelLines, Func<Action<RunSnapshot>, CancellationToken, RunSnapshot> program)
    {
        ArgumentNullException.ThrowIfNull(channelLines);
        ArgumentNullException.ThrowIfNull(program);
        Channel = Program.NewScreenChannel(channelLines);
        _launch = new DiagnosticsLaunch(Channel);
        _launch.Show(program);
    }

    /// <summary>Gets the run's screen channel, which the fixture attaches to its application session.</summary>
    public ScreenChannel Channel { get; }

    /// <summary>Starts the run on its own thread, once: what the boot show's thump calls.</summary>
    public void Start() => _launch.Start();

    /// <summary>Ends the run once the desktop has returned, as the launch does, and gives the exit code.</summary>
    /// <param name="desktopResult">The desktop's exit code.</param>
    /// <returns>The desktop's exit code, made nonzero when the run did not pass.</returns>
    public int Finish(int desktopResult) => _launch.Finish(desktopResult);

    /// <inheritdoc />
    public void Dispose() => _launch.Dispose();
}
