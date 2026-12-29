// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop;
using Denice.Desktop.Frames;
using Denice.Engine;
using Denice.TestHelpers;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>Windows desktop behavior that needs no graphics adapter, run on every Windows test leg.</summary>
public sealed class DesktopBehaviorTests
{
    [Fact]
    public void WindowOpensWithAClientAreaPumpsAndDisposesCleanly()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        WindowsWindow window = WindowsWindow.Create(320, 240);
        try
        {
            Assert.True(window.IsOpen);
            Assert.NotNull(window.Handle);
            SKSizeI client = window.GetClientSize();
            Assert.True(client.Width > 0 && client.Height > 0);
            window.Pump(SceneFit.FollowsWindow);
            Assert.True(window.IsOpen);
        }
        finally
        {
            window.Dispose();
        }

        window.Dispose();
        Assert.False(window.IsOpen);
        Assert.False(window.CleanupFailed);
    }

    [Fact]
    public void MediaFoundationSessionClosesOnlyOnItsOpeningThread()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        MfNative.Session session = ServiceLookup.Get<IMfNative>().OpenSession();
        try
        {
            Exception? wrongThread = null;
            var other = new Thread(() => wrongThread = Record.Exception(session.Dispose)) { IsBackground = true };
            other.Start();
            other.Join();

            InvalidOperationException refusal = Assert.IsType<InvalidOperationException>(wrongThread);
            Assert.Equal("Media Foundation must close on the thread that initialized COM.", refusal.Message);
        }
        finally
        {
            // The owning thread always releases Media Foundation and COM, even after a failed assertion.
            session.Dispose();
        }

        session.Dispose();
    }

    [Fact]
    public void GpuContextUsesAHardwareAdapterOrRefusesSoftwareRendering()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        WindowsGpuContext? context = null;
        Exception? failure = Record.Exception(() => context = WindowsGpuContext.Create());
        using (context)
        {
            if (failure is null)
            {
                // A context exists only on a hardware adapter, never the Microsoft Basic Render Driver.
                Assert.DoesNotContain("vendor=0x1414; device=0x008C", context!.DescribeAdapter(), StringComparison.Ordinal);
            }
            else
            {
                InvalidOperationException refusal = Assert.IsType<InvalidOperationException>(failure);
                Assert.StartsWith("No hardware D3D11 adapter with video support is available; software rendering is not substituted.", refusal.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void ARecordingThatCannotStart_EndsTheRunWithItsErrorBeforeTheBrowserStarts_AndKeepsAnExistingFile()
    {
        // The recorder is created on the compositor's device before the mixer and browser start. On a hardware adapter the
        // existing destination refuses the recorder; on a host without one the compositor refuses first. Either way the run
        // ends with that error before any frame is presented or the browser starts, and the existing file is untouched. The
        // run's platform (the desktop, its window, encoder and mixer) is registered fresh on the test's layer, so this run
        // leaves production's shared services untouched.
        using TestLayer t = TestLookup.BeginReal();
        t.Register(PlatformServices.Register);

        // The recorder must refuse the path before startup. Keep its timeline offline without constructing
        // a startup plan from both the production platform and the fixture's second platform registration.
        _ = t.Use(FakeStartupOnline.Create(new StartupOnlineSwitch()));
        string directory = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-windows-recording-");
        try
        {
            string existing = Path.Combine(directory, "existing.mp4");
            ServiceLookup.Get<IFileWriter>().WriteAllText(existing, "existing recording");
            var session = FixedApplicationSession.Create(new Uri("http://127.0.0.1/"));
            IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();

            // The run's clock, from the lookup: one whose short waits end at once.
            TimeProvider clock = InstantWaitClock.Create();
            _ = t.Use(clock).Settings(s => s.Run(existing));
            Exception? failure = Record.Exception(() => desktop.RunAndShutDown(run => run.Run(session, QuietStartup.Create(clock))));

            Assert.NotNull(failure);
            Assert.IsNotType<ServiceRegistrationException>(failure);
            Assert.Equal("existing recording", ServiceLookup.Get<IFileReader>().ReadAllText(existing));
            Assert.Contains("Rendered 0 frames;", desktop.LastFrameStatistics, StringComparison.Ordinal);
            RecordingAssert.NoError(desktop.LastRecordingError);
        }
        finally
        {
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(directory, true);
        }
    }

    [Fact]
    public void AnUnsafeBrowserGpuCopyEndsTheProcessThroughTheOwnedEnvironment()
    {
        // The termination calls the environment's FailFast with the reason; the fake environment throws where the real one
        // ends the process.
        using TestLayer t = TestLookup.Begin(Unfaked.Fail).Use<IEnvironment>(FakeEnvironment.ForHost()).Shared<IBrowserGpuCopyTermination>(_ => new BrowserGpuCopyTermination());
        FakeFailFastException ended = Assert.Throws<FakeFailFastException>(() => ServiceLookup.Get<IBrowserGpuCopyTermination>().Terminate("copy still pending"));
        Assert.Equal("copy still pending", ended.Message);
    }

    [Fact]
    public void TheTerminationRequiresAnEnvironment()
    {
        // The termination gets the environment where it ends the process: with none, it is refused by name.
        using TestLayer t = TestLookup.Begin(Unfaked.Fail).Shared<IBrowserGpuCopyTermination>(_ => new BrowserGpuCopyTermination());
        ServiceRegistrationException refused = Assert.Throws<ServiceRegistrationException>(() => ServiceLookup.Get<IBrowserGpuCopyTermination>().Terminate("copy still pending"));
        Assert.Contains(nameof(IEnvironment), refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 0, 0, (int)WindowsSharedFrame.CompletionStep.Done)]
    [InlineData(0, 0, 11, (int)WindowsSharedFrame.CompletionStep.Done)]
    [InlineData(1, 0, 0, (int)WindowsSharedFrame.CompletionStep.Wait)]
    [InlineData(1, 0, 10, (int)WindowsSharedFrame.CompletionStep.Wait)]
    [InlineData(1, 0, 11, (int)WindowsSharedFrame.CompletionStep.DeadlinePassed)]
    [InlineData(unchecked((int)0x887A0005), 0, 0, (int)WindowsSharedFrame.CompletionStep.DeviceLost)]
    [InlineData(unchecked((int)0x887A0007), 0, 0, (int)WindowsSharedFrame.CompletionStep.DeviceLost)]
    [InlineData(1, unchecked((int)0x887A0006), 11, (int)WindowsSharedFrame.CompletionStep.DeviceLost)]
    [InlineData(unchecked((int)0x80004005), unchecked((int)0x887A0020), 0, (int)WindowsSharedFrame.CompletionStep.DeviceLost)]
    [InlineData(unchecked((int)0x80004005), unchecked((int)0x887A0001), 0, (int)WindowsSharedFrame.CompletionStep.DeviceLost)]
    [InlineData(unchecked((int)0x80004005), 0, 0, (int)WindowsSharedFrame.CompletionStep.QueryFailed)]
    [InlineData(unchecked((int)0x80070057), 0, 0, (int)WindowsSharedFrame.CompletionStep.QueryFailed)]
    public void GpuCopyCompletionFollowsTheApprovedPolicy(int queryStatus, int removedReason, int elapsedSeconds, int expected)
    {
        // Deadline: the fixed browser GPU copy timeout, 10 s: done returns, pending waits until the deadline then ends the process,
        // a removed or reset device is an ordinary error, and an unexplained failure on a live device ends the process.
        Assert.Equal((WindowsSharedFrame.CompletionStep)expected, WindowsSharedFrame.Classify(queryStatus, removedReason, TimeSpan.FromSeconds(elapsedSeconds), TimeSpan.FromSeconds(10)));
    }
}
