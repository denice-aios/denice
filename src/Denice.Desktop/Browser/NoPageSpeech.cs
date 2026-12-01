// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Browser;

/// <summary>
/// The page speech of a desktop with no speech service to run: on macOS and Windows page speech travels with the redirected
/// browser audio, and on Linux without a speech engine there is none.
/// </summary>
internal sealed class NoPageSpeech : IPageSpeech
{
    private NoPageSpeech()
    {
    }

    /// <inheritdoc />
    public string? ExtensionDirectory => null;

    /// <summary>Gets the shared instance.</summary>
    internal static IPageSpeech Instance { get; } = new NoPageSpeech();

    /// <inheritdoc />
    public void Start(IApplicationSession application, TimeProvider clock)
    {
        // No speech service to start.
    }

    /// <inheritdoc />
    public void Stop()
    {
        // No speech service to stop.
    }
}
