// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Browser;

/// <summary>
/// The page speech of a desktop with no speech service to run: on macOS and Windows page speech travels with the redirected
/// browser audio, and on Linux without a speech engine there is none.
/// </summary>
internal sealed class NoPageSpeech : IPageSpeech
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NoPageSpeech"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal NoPageSpeech()
    {
    }

    /// <inheritdoc />
    public string? ExtensionDirectory => null;

    /// <inheritdoc />
    public void Start(IApplicationSession application, TimeProvider clock)
    {
        // No speech service to start.
    }

    /// <inheritdoc />
    public void Shutdown()
    {
        // No speech service to stop.
    }
}
