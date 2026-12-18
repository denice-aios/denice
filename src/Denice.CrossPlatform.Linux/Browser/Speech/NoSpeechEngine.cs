// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The production speech engine while DENICE ships none (<see cref="LinuxSpeechEngines.Installed"/>): it offers no voice,
/// and an utterance asked of it ends at once in an error saying so. Page speech is never built in production while no
/// engine is installed, so nothing reaches it there; it is what the lookup hands page speech's code on Linux, and tests
/// register their own engine.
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
