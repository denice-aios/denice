// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux redirection proof's CEF switches over the product's Linux host (core-layering design §7): Chromium's own
/// Linux page speech runs only with enable-speech-dispatcher, left out when the speech extension speaks instead, and the
/// explicit-device case needs media permission granted without a prompt. Linux proof builds only.
/// </summary>
/// <param name="inner">The product host.</param>
/// <param name="speech">The page speech the browser runs with.</param>
internal sealed class ProofChromiumHost(IChromiumHost inner, IPageSpeech speech) : IChromiumHost
{
    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings) => inner.ConfigureSettings(settings);

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        inner.ConfigureCommandLine(commandLine);
        if (speech.ExtensionDirectory is null)
        {
            commandLine.AppendSwitch("enable-speech-dispatcher");
        }

        commandLine.AppendSwitch("use-fake-ui-for-media-stream");
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) => inner.ForwardFrame(sink, type, info);
}
