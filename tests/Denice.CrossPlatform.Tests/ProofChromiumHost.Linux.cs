// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux redirection proof's CEF switches over the product's Linux host (core-layering design §7): Chromium's own
/// Linux page speech runs only with enable-speech-dispatcher, left out when the speech extension speaks instead, and the
/// explicit-device case needs media permission granted without a prompt. On the ALSA pass it names Chromium's ALSA output
/// device. A proof's test layer wraps the product host with
/// it (<c>t.Wrap&lt;IChromiumHost&gt;</c>); the page speech the browser runs with is the layer's. Linux targets only.
/// </summary>
/// <param name="inner">The product host.</param>
internal sealed class ProofChromiumHost(IChromiumHost inner) : IChromiumHost
{
    /// <summary>
    /// The output the explicit-device case selects by label: the container's PulseAudio sink on the sound server passes, and
    /// the ALSA device Chromium plays to on the ALSA pass.
    /// </summary>
    internal const string ExplicitDevice = "denice_explicit";

    /// <inheritdoc />
    public string BrowserHelper => inner.BrowserHelper;

    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings) => inner.ConfigureSettings(settings);

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        inner.ConfigureCommandLine(commandLine);
        if (ServiceLookup.Get<IPageSpeech>().ExtensionDirectory is null)
        {
            commandLine.AppendSwitch("enable-speech-dispatcher");
        }

        commandLine.AppendSwitch("use-fake-ui-for-media-stream");

        // With no sound server (the ALSA pass) and no sound card, Chromium would see no output device and play to its own
        // fake output. Naming an ALSA output device makes Chromium list it and open it for every stream; the container's
        // ALSA config defines it in front of the null device, and the redirection takes Chromium's opens of it.
        if (string.Equals(ServiceLookup.Get<IEnvironment>().GetEnvironmentVariable("DENICE_AUDIO_SERVER"), "none", StringComparison.Ordinal))
        {
            commandLine.AppendSwitch("alsa-output-device", ExplicitDevice);
        }
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) => inner.ForwardFrame(sink, type, info);
}
