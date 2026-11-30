// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>Creates the Windows browser mixer: the shared <see cref="BrowserMixer"/> played by its own output, normally a <see cref="WasapiMixerOutput"/>.</summary>
internal static class WindowsBrowserAudio
{
    /// <summary>Creates the stopped mixer on the system's default render endpoint.</summary>
    /// <returns>The mixer.</returns>
    internal static BrowserMixer Create() => Create(core => WasapiMixerOutput.Create(core.Fail));

    /// <summary>Creates the stopped mixer with the given output.</summary>
    /// <param name="createOutput">Creates the mixer's output for its core when the mixer starts.</param>
    /// <returns>The mixer.</returns>
    internal static BrowserMixer Create(Func<MixerCore, IMixerOutput> createOutput)
    {
        ArgumentNullException.ThrowIfNull(createOutput);
        return BrowserMixer.Create((core, _) => createOutput(core));
    }
}
