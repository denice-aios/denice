// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The placeholder speech engine while DENICE ships none (<see cref="LinuxSpeechEngines.Installed"/>): it offers no voice,
/// and an utterance asked of it ends at once in an error saying so. Page speech is never built in production while no
/// engine is installed, so nothing reaches it there; it is registered so the lookup's ISpeechEngine is registered on Linux
/// (DN0111), and tests register their own engine. It must be replaced when an engine ships: a Linux test
/// (DesktopBehaviorTests.ThePlaceholderSpeechEngine_IsRegisteredOnlyWhileNoEngineIsInstalled) fails while
/// <see cref="LinuxSpeechEngines.Installed"/> is true and this is still the registered engine, so DN0111 finding the
/// placeholder registered can never hide a missing real one.
/// </summary>
internal sealed class NoSpeechEngine : ISpeechEngine
{
    /// <summary>Initializes a new instance of the <see cref="NoSpeechEngine"/> class; made only in
    /// <see cref="Registration.Register"/>.</summary>
    internal NoSpeechEngine()
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<SpeechVoice> Voices => [];

    /// <inheritdoc />
    public void Speak(SpeechRequest request, SpeechUtterance utterance)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        utterance.OnError("No speech engine is installed.");
    }

    /// <inheritdoc />
    public void Cancel()
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
