// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IAccessibilityDisplay"/> adapter: the single owner of AppKit's <c>NSWorkspace</c> family in the
/// native owner table, its class and its <c>NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification</c> name. Its
/// <c>[UnmanagedCallersOnly]</c> block invoke only calls the <see cref="IAccessibilityDisplayTarget"/>. Objective-C
/// messages go through <see cref="IObjectiveCRuntime"/>. It is <c>internal</c>, made only in its assembly's
/// <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed unsafe class AccessibilityDisplay : IAccessibilityDisplay
{
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private const string ChangeNotification = "NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification";
    private const string BlockSignature = "v16@?0@8";

    // The native callback slot, read only inside the notification block below: the target the change is reported to.
    private static IAccessibilityDisplayTarget? changeTarget;

    // A system framework is never unloaded while the process runs: it is loaded once and its handle kept for the process
    // here, in its owner.
    private static nint appKitLibrary;

    // The notification block, kept for the process: the notification center keeps the observer that calls it.
    private static nint observerBlock;

    /// <summary>
    /// Initializes a new instance of the <see cref="AccessibilityDisplay"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal AccessibilityDisplay()
    {
    }

    /// <inheritdoc />
    public bool ShouldReduceMotion()
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.SendBool(Workspace(runtime), runtime.Selector("accessibilityDisplayShouldReduceMotion"));
    }

    /// <inheritdoc />
    public void Observe(IAccessibilityDisplayTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Interlocked.CompareExchange(ref changeTarget, target, null) is not null)
        {
            throw new InvalidOperationException("The Mac's accessibility display options are already observed in this process.");
        }

        // The notification's name is AppKit's exported NSString constant; the block is global, never freed, and the
        // center keeps the observer it returns for the rest of the process.
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint name = *(nint*)NativeLibrary.GetExport(LoadAppKit(), ChangeNotification);
        nint center = runtime.Call(Workspace(runtime), "notificationCenter");
        observerBlock = runtime.GlobalBlock((nint)(delegate* unmanaged<nint, nint, void>)&OnOptionsChanged, BlockSignature);
        if (runtime.Send(center, runtime.Selector("addObserverForName:object:queue:usingBlock:"), name, 0, 0, observerBlock) == 0)
        {
            throw new InvalidOperationException("The workspace's notification center did not add the accessibility display options observer.");
        }
    }

    private static nint Workspace(IObjectiveCRuntime runtime)
    {
        _ = LoadAppKit();
        nint workspace = runtime.Call(runtime.Class("NSWorkspace"), "sharedWorkspace");
        return workspace != 0 ? workspace : throw new InvalidOperationException("AppKit has no shared NSWorkspace.");
    }

    private static nint LoadAppKit()
    {
        if (appKitLibrary == 0)
        {
            appKitLibrary = NativeLibrary.Load(AppKit);
        }

        return appKitLibrary;
    }

    [UnmanagedCallersOnly]
    private static void OnOptionsChanged(nint block, nint notification) => changeTarget?.OptionsChanged();
}
