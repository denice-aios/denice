// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Proof;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS browser-audio redirection proof (Denice.CrossPlatform.MacOS.Proof): the probe records the render cycles,
/// each stream's pulls and the timed events from spans and plain values, and writes its report through the Objective-C
/// runtime owner's NSLog; registering the proof on a layer makes one probe the core-audio and trace probe there, and
/// without them neither is on.
/// </summary>
public sealed class MacRedirectionProofTests
{
    [Fact]
    public void TheProbeRecordsCyclesPullsAndEventsAndReportsThem()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        var probe = new MacRedirectionProof();
        var core = new MixerCore();
        using var stream = new RedirectedStream(new AudioUnitReference(0x51));
        float[] silent = new float[4];
        float[] sounding = [0, 0.5f, 0.25f, 0];

        probe.OnCycle(1_000, 4, core);
        probe.OnPull(stream, 0, silent, silent);
        probe.OnPull(stream, 1, sounding, silent);
        probe.OnControl("start-after-register", new AudioUnitReference(0x51), stream, core);
        probe.OnControl("dispose", new AudioUnitReference(0x52), null, null);
        probe.Note("an event");
        probe.Count("a counter", 2);
        probe.RecordCall(new FakeStream(0x51), "start", null);
        probe.OwnHandle(new FakeStream(0x51));

        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint pool = runtime.Call(runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            probe.Report(core);
        }
        finally
        {
            runtime.Release(pool);
        }

        Assert.Throws<ArgumentNullException>(() => probe.Report(null!));
    }

    [Fact]
    public void RegisteringTheProofMakesOneProbeTheCoreAudioAndTraceProbe()
    {
        using (TestLookup.Begin(Unfaked.Production).Register(Denice.CrossPlatform.MacOS.Proof.Registration.Register))
        {
            MacRedirectionProof probe = Assert.IsType<MacRedirectionProof>(ServiceLookup.Get<ICoreAudioProbe>());
            Assert.Same(probe, ServiceLookup.Get<IRedirectionProbe>());
            Assert.True(ServiceLookup.Get<IAudioTrace>().IsOn);
        }

        using TestLayer product = TestLookup.Begin(Unfaked.Production);
        Assert.IsType<NoCoreAudioProbe>(ServiceLookup.Get<ICoreAudioProbe>());
        Assert.False(ServiceLookup.Get<IAudioTrace>().IsOn);
    }
}
