// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS Reduce Motion setting (<see cref="IReduceMotionSetting"/> over AppKit's workspace owner,
/// <see cref="IAccessibilityDisplay"/>) against the real AppKit: no window, display or GPU is needed, so it runs on every
/// Mac leg. The process observes the workspace's notification once, so one test covers the read and the change signal.
/// </summary>
public sealed class MacReduceMotionTests
{
    private const string ChangeNotification = "NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification";

    [Fact]
    public void TheSettingIsTheWorkspacesAndItsChangeNotificationIsASignalTakenOnce()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IReduceMotionSetting setting = ServiceLookup.Get<IReduceMotionSetting>();
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint pool = runtime.Call(runtime.Class("NSAutoreleasePool"), "new");
        try
        {
            Assert.Equal(ServiceLookup.Get<IAccessibilityDisplay>().ShouldReduceMotion(), setting.Read());
            Assert.False(setting.TakeChange(), "nothing changed since the first read");

            // macOS posts the notification when the user changes the setting; posting it here is the same signal.
            nint center = runtime.Call(runtime.Call(runtime.Class("NSWorkspace"), "sharedWorkspace"), "notificationCenter");
            _ = runtime.Send(center, runtime.Selector("postNotificationName:object:"), runtime.NewString(ChangeNotification), 0);

            Assert.True(setting.TakeChange(), "the workspace's notification is the change signal");
            Assert.False(setting.TakeChange(), "a signal is taken once");
            Assert.Equal(ServiceLookup.Get<IAccessibilityDisplay>().ShouldReduceMotion(), setting.Read());
        }
        finally
        {
            runtime.Release(pool);
        }
    }
}
