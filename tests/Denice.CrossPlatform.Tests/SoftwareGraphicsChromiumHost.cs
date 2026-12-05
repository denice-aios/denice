// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A product host whose Chromium renders without GPU hardware, for the browser fixtures on runners that have none
/// (Category=SoftwareGraphics). After the product's switches it selects a software ANGLE backend with
/// <c>--use-gl=angle --use-angle=&lt;backend&gt;</c>: <see cref="SwiftShader"/>, Chromium's own software renderer, as
/// Chromium's SwiftShader documentation gives it (https://chromium.googlesource.com/chromium/src/+/main/docs/gpu/swiftshader.md),
/// or on Windows <see cref="D3D11Warp"/>, Direct3D 11 on Windows' software rasterizer, whose D3D11 device can share the
/// textures CEF hands over (the ANGLE names are in https://chromium.googlesource.com/chromium/src/+/main/ui/gl/gl_switches.cc).
/// Plain <c>swiftshader</c> and <c>d3d11-warp</c> keep Chromium's GPU-accelerated path on the software driver; only their
/// <c>-webgl</c> variants turn GPU compositing off (gpu/config/gpu_util.cc). The SwiftShader document also gives
/// <c>--enable-unsafe-swiftshader</c>, the opt-in Chromium requires before it runs WebGL on SwiftShader; the fixture pages
/// use no WebGL, but a page that did would otherwise fail rather than render. A later switch of the same name replaces the
/// product's value (Linux's <c>use-angle=gl-egl</c>). Product code never adds these switches: only a test wraps its host in
/// this one.
/// </summary>
/// <param name="inner">The product host.</param>
/// <param name="backend">The ANGLE backend: <see cref="SwiftShader"/> or <see cref="D3D11Warp"/>.</param>
internal sealed class SoftwareGraphicsChromiumHost(IChromiumHost inner, string backend) : IChromiumHost
{
    /// <summary>ANGLE on SwiftShader, Chromium's software renderer (macOS, Linux).</summary>
    internal const string SwiftShader = "swiftshader";

    /// <summary>ANGLE on Direct3D 11 with Windows' WARP software rasterizer (Windows).</summary>
    internal const string D3D11Warp = "d3d11-warp";

    /// <inheritdoc />
    public IReadOnlyList<string> DisabledFeatures => inner.DisabledFeatures;

    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings) => inner.ConfigureSettings(settings);

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        inner.ConfigureCommandLine(commandLine);
        commandLine.AppendSwitch("use-gl", "angle");
        commandLine.AppendSwitch("use-angle", backend);
        commandLine.AppendSwitch("enable-unsafe-swiftshader");
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) => inner.ForwardFrame(sink, type, info);

    /// <inheritdoc />
    public CefAudioHandler? CreateAudioHandler(IPlatformBrowserAudioSink sink) => inner.CreateAudioHandler(sink);
}
