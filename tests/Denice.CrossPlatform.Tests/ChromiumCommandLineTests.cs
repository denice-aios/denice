// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The switches every OS gives Chromium's command line (<see cref="CefChromiumRuntime.CommandLineSwitches"/>): Chrome's AI
/// page-content extraction is off (#250), in the one disable-features switch, whatever the graphics and speech set-up.
/// </summary>
public sealed class ChromiumCommandLineTests
{
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, "speech")]
    [InlineData(false, "speech")]
    public void TheCommandLine_TurnsOffAiPageContentExtraction_InItsOneDisableFeaturesSwitch(bool graphicsInProcess, string? speechExtension)
    {
        IReadOnlyList<CefChromiumRuntime.CommandLineSwitch> switches = CefChromiumRuntime.CommandLineSwitches(graphicsInProcess, speechExtension);

        string[] disabled = Assert.Single(switches, s => string.Equals(s.Name, "disable-features", StringComparison.Ordinal)).Value!.Split(',');
        Assert.Contains("ContextualCueing", disabled);
        Assert.Contains("GlicZeroStateSuggestions", disabled);
        Assert.Contains("AudioServiceOutOfProcess", disabled);
        Assert.Equal(speechExtension is not null, disabled.Contains("DisableLoadExtensionCommandLineSwitch", StringComparer.Ordinal));
    }
}
