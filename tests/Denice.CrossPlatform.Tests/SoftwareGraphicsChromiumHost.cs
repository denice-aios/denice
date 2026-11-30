// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A product host whose Chromium renders without GPU hardware, for the browser fixtures on runners that have none
/// (Category=SoftwareGraphics). After the product's switches it selects ANGLE's SwiftShader backend, Chromium's own
/// software renderer: <c>--use-gl=angle --use-angle=swiftshader</c>, as Chromium's SwiftShader documentation gives it
/// (https://chromium.googlesource.com/chromium/src/+/main/docs/gpu/swiftshader.md). That document also gives
/// <c>--enable-unsafe-swiftshader</c>, the opt-in Chromium now requires before it runs WebGL on SwiftShader; the fixture
/// pages use no WebGL, but a page that did would otherwise fail rather than render. A later switch of the same name
/// replaces the product's value (Linux's <c>use-angle=gl-egl</c>). Product code never adds these switches: only a test
/// wraps its host in this one.
/// </summary>
/// <param name="inner">The product host.</param>
internal sealed class SoftwareGraphicsChromiumHost(IChromiumHost inner) : IChromiumHost
{
    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings) => inner.ConfigureSettings(settings);

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        inner.ConfigureCommandLine(commandLine);
        commandLine.AppendSwitch("use-gl", "angle");
        commandLine.AppendSwitch("use-angle", "swiftshader");
        commandLine.AppendSwitch("enable-unsafe-swiftshader");
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) => inner.ForwardFrame(sink, type, info);

    /// <inheritdoc />
    public CefAudioHandler? CreateAudioHandler(IPlatformBrowserAudioSink sink) => inner.CreateAudioHandler(sink);
}
