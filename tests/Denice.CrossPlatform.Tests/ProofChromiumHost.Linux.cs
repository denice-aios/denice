// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux redirection proof's CEF switches over the product's Linux host (core-layering design §7): Chromium's own
/// Linux page speech runs only with enable-speech-dispatcher, left out when the speech extension speaks instead, and the
/// explicit-device case needs media permission granted without a prompt. A proof's test layer wraps the product host with
/// it (<c>t.Wrap&lt;IChromiumHost&gt;</c>); the page speech the browser runs with is the layer's. Linux proof builds only.
/// </summary>
/// <param name="inner">The product host.</param>
internal sealed class ProofChromiumHost(IChromiumHost inner) : IChromiumHost
{
    /// <inheritdoc />
    public IReadOnlyList<string> DisabledFeatures => inner.DisabledFeatures;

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
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) => inner.ForwardFrame(sink, type, info);
}
