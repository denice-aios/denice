// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Browser;

/// <summary>
/// The page speech a desktop run starts before the browser and stops after CEF shutdown, before the mixer it plays through
/// is released: on Linux the speech extension's service; where speech travels with the redirected audio, or no speech
/// engine is installed, <see cref="NoPageSpeech"/>.
/// </summary>
public interface IPageSpeech
{
    /// <summary>Gets the speech extension the browser loads while page speech is started, or null for none.</summary>
    string? ExtensionDirectory { get; }

    /// <summary>Starts serving page speech for the run.</summary>
    /// <param name="application">The run's application session.</param>
    /// <param name="clock">The run's clock.</param>
    void Start(IApplicationSession application, TimeProvider clock);

    /// <summary>Stops page speech, closing its connections; called after CEF shutdown.</summary>
    void Shutdown();
}
