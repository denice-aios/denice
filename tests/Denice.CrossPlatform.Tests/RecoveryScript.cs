// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Drives a scripted browser and application session for page-follower tests: the test sets the session state and the
/// browser's load result, and reads back every navigation and whether the session was started.
/// </summary>
public sealed class RecoveryScript
{
    /// <summary>The scripted startup page.</summary>
    internal static readonly Uri StartupAddress = new("data:text/html,startup");

    /// <summary>Gets every URL the browser was asked to navigate to, in order.</summary>
    internal List<Uri> Navigations { get; } = [];

    /// <summary>Gets or sets the session's current state.</summary>
    internal ApplicationPageState State { get; set; } = new(0, null, null);

    /// <summary>Gets or sets a value indicating whether the current navigation has loaded.</summary>
    internal bool Ready { get; set; }

    /// <summary>Gets or sets the current navigation's load failure.</summary>
    internal string? LoadError { get; set; }

    /// <summary>Gets or sets the number of times the session was started.</summary>
    internal int Starts { get; set; }

    /// <summary>Gets the most recent navigation.</summary>
    internal Uri Last => Navigations[^1];

    /// <summary>Creates the scripted browser.</summary>
    /// <returns>The browser.</returns>
    internal IPlatformBrowser Browser() => ScriptedRecoveryBrowser.Create(this);

    /// <summary>Creates the scripted session.</summary>
    /// <returns>The session.</returns>
    internal IApplicationSession Session() => ScriptedRecoverySession.Create(this);
}
