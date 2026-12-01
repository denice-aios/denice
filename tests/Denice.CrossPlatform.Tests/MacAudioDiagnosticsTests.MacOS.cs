// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Diagnostics;
using Denice.Desktop.Audio;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS browser-audio diagnostics (Denice.CrossPlatform.MacOS.Diagnostics): the probe records the render cycles,
/// each stream's pulls and the timed events from spans and plain values, and writes its report through the Objective-C
/// runtime owner's NSLog; installing it makes it the diagnostics and trace probe, and removing it stops both.
/// </summary>
[Collection(AudioTraceTests.Collection)]
public sealed class MacAudioDiagnosticsTests
{
    [Fact]
    public void TheProbeRecordsCyclesPullsAndEventsAndReportsThem()
    {
        var probe = new CoreAudioDiagnostics();
        var core = new MixerCore();
        using RedirectedStream stream = RedirectedStream.Create(0x51);
        float[] silent = new float[4];
        float[] sounding = [0, 0.5f, 0.25f, 0];

        probe.OnCycle(1_000, 4, core);
        probe.OnPull(stream, 0, silent, silent);
        probe.OnPull(stream, 1, sounding, silent);
        probe.OnControl("start-after-register", 0x51, stream, core);
        probe.OnControl("dispose", 0x52, null, null);
        probe.Note("an event");
        probe.Count("a counter", 2);
        probe.Call(0x51, "start", null);
        probe.OwnHandle(0x51);

        nint pool = MacOS.Native.ObjectiveCRuntime.Shared.Call(MacOS.Native.ObjectiveCRuntime.Shared.Class("NSAutoreleasePool"), "new");
        try
        {
            probe.Report(core);
        }
        finally
        {
            MacOS.Native.ObjectiveCRuntime.Shared.Release(pool);
        }

        Assert.Throws<ArgumentNullException>(() => probe.Report(null!));
    }

    [Fact]
    public void InstallingTheProbeMakesItTheDiagnosticsAndTraceProbe()
    {
        CoreAudioDiagnostics probe = CoreAudioDiagnostics.Install();
        try
        {
            Assert.Same(probe, MacAudioDiagnostics.Probe);
            Assert.True(AudioTrace.IsOn);
        }
        finally
        {
            MacAudioDiagnostics.Use(null);
        }

        Assert.Null(MacAudioDiagnostics.Probe);
        Assert.False(AudioTrace.IsOn);
    }
}
