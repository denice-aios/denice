// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IAppKitApplication"/> adapter: the Cocoa application subclass implementing the CefAppProtocol
/// send-event nesting contract, registered with the Objective-C runtime through stable <c>[UnmanagedCallersOnly]</c>
/// method addresses, and the event loop over it. It is the single owner of AppKit's <c>NSApplication</c> family in the
/// native owner table. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed unsafe class AppKitApplication : IAppKitApplication
{
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private const string ClassName = "DeniceApplication";

    // NSActivityOptions: NSActivityUserInitiatedAllowingIdleSystemSleep (0x00EFFFFF) | NSActivityLatencyCritical
    // (0xFF00000000), from Foundation's NSProcessInfo.h.
    private const long TimelyActivityOptions = 0x00EFFFFFL | 0xFF00000000L;
    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;
    private static bool handlingEvent;
    private static bool quit;
    private readonly nint _application;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private AppKitApplication(nint application) => _application = application;

    /// <inheritdoc />
    public bool QuitRequested => quit;

    /// <inheritdoc />
    public nint CreatePool() => Runtime.Call(Runtime.Class("NSAutoreleasePool"), "new");

    /// <inheritdoc />
    public void ReleasePool(nint pool) => Runtime.Release(pool);

    /// <inheritdoc />
    public nint NextEvent()
    {
        nint distantPast = Runtime.Call(Runtime.Class("NSDate"), "distantPast");
        nint mode = Runtime.NewString("kCFRunLoopDefaultMode");

        // The date and the mode are object references, passed in the same integer registers as the mask.
        return Runtime.Send(_application, Runtime.Selector("nextEventMatchingMask:untilDate:inMode:dequeue:"), nuint.MaxValue, unchecked((nuint)distantPast), unchecked((nuint)mode), 1);
    }

    /// <inheritdoc />
    public void SendEvent(nint evt) => Runtime.Call(_application, "sendEvent:", evt);

    /// <inheritdoc />
    public void UpdateWindows() => Runtime.Call(_application, "updateWindows");

    /// <inheritdoc />
    public IDisposable BeginTimelyActivity(string reason)
    {
        nint processInfo = Runtime.Call(Runtime.Class("NSProcessInfo"), "processInfo");
        nint activity = Runtime.Send(processInfo, Runtime.Selector("beginActivityWithOptions:reason:"), unchecked((nint)TimelyActivityOptions), Runtime.NewString(reason));

        // The returned activity is not owned by the caller; it is retained until it ends.
        return new Activity(processInfo, Runtime.Call(activity, "retain"));
    }

    /// <summary>Registers the Cocoa application subclass and starts the main application; once per process, on the main thread.</summary>
    /// <returns>The application, as its interface.</returns>
    internal static IAppKitApplication Create()
    {
        _ = NativeLibrary.Load(AppKit);
        nint cls = Runtime.AllocateClass(Runtime.Class("NSApplication"), ClassName);
        if (cls == 0)
        {
            throw new InvalidOperationException("The DENICE Cocoa application class already exists.");
        }

        Add(cls, "isHandlingSendEvent", (nint)(delegate* unmanaged<nint, nint, byte>)&IsHandling, "c@:");
        Add(cls, "setHandlingSendEvent:", (nint)(delegate* unmanaged<nint, nint, byte, void>)&SetHandling, "v@:c");
        Add(cls, "sendEvent:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&SendEventNested, "v@:@");
        Add(cls, "terminate:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Terminate, "v@:@");
        Runtime.RegisterClass(cls);
        nint application = Runtime.Call(cls, "sharedApplication");
        Runtime.Call(application, "setActivationPolicy:", 0);
        Runtime.Call(application, "finishLaunching");
        Runtime.Call(application, "activateIgnoringOtherApps:", 1);
        return new AppKitApplication(application);
    }

    /// <summary>Attaches the CEF protocol after its framework registers the native protocol object.</summary>
    internal static void AttachCefProtocol()
    {
        nint protocol = Runtime.Protocol("CefAppProtocol");
        if (protocol != 0)
        {
            _ = Runtime.AddProtocol(Runtime.Class(ClassName), protocol);
        }
    }

    private static void Add(nint cls, string selector, nint method, string encoding)
    {
        if (!Runtime.AddMethod(cls, Runtime.Selector(selector), method, encoding))
        {
            throw new InvalidOperationException($"Cannot register Cocoa method {selector}.");
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsHandling(nint self, nint command) => handlingEvent ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static void SetHandling(nint self, nint command, byte value) => handlingEvent = value != 0;

    [UnmanagedCallersOnly]
    private static void Terminate(nint self, nint command, nint sender) => quit = true;

    [UnmanagedCallersOnly]
    private static void SendEventNested(nint self, nint command, nint evt)
    {
        bool previous = handlingEvent;
        handlingEvent = true;
        Runtime.SendSuper(self, Runtime.Class("NSApplication"), command, evt);
        handlingEvent = previous;
    }

    /// <summary>One running <c>NSProcessInfo</c> activity, ended once on disposal.</summary>
    private sealed class Activity(nint processInfo, nint activity) : IDisposable
    {
        private nint _activity = activity;

        public void Dispose()
        {
            nint ending = Interlocked.Exchange(ref _activity, 0);
            if (ending != 0)
            {
                _ = Runtime.Call(processInfo, "endActivity:", ending);
                Runtime.Release(ending);
            }
        }
    }
}
