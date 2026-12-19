// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="IAppKitApplication"/> adapter: the Cocoa application subclass implementing the CefAppProtocol
/// send-event nesting contract, registered with the Objective-C runtime through stable <c>[UnmanagedCallersOnly]</c>
/// method addresses, and the event loop over it; <see cref="Start"/> registers the subclass and starts the application.
/// It is the single owner of AppKit's <c>NSApplication</c> family in the native owner table. It is <c>internal</c>, made
/// only in its assembly's <c>Registration.Register</c> and handed out only as its interface.
/// </summary>
internal sealed unsafe class AppKitApplication : IAppKitApplication
{
    private const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private const string ClassName = "DeniceApplication";

    // NSActivityOptions: NSActivityUserInitiatedAllowingIdleSystemSleep (0x00EFFFFF) | NSActivityLatencyCritical
    // (0xFF00000000), from Foundation's NSProcessInfo.h.
    private const long TimelyActivityOptions = 0x00EFFFFFL | 0xFF00000000L;

    // Kept for the process (NativeOwnerTable.KeepsForProcess): loaded on first use and never unloaded.
    private static readonly Lazy<nint> AppKitLibrary = new(() => NativeLibrary.Load(AppKit));

    // Native callback slot: read only inside the CefAppProtocol callbacks (IsHandling, SendEventNested), on the main thread.
    private static bool handlingEvent;

    private nint _application;
    private bool _quitRequested;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppKitApplication"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal AppKitApplication()
    {
    }

    /// <inheritdoc />
    public bool QuitRequested => _quitRequested;

    /// <inheritdoc />
    public void Start()
    {
        if (_application != 0)
        {
            return;
        }

        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        LoadAppKit();
        nint cls = runtime.AllocateClass(runtime.Class("NSApplication"), ClassName);
        if (cls == 0)
        {
            throw new InvalidOperationException("The DENICE Cocoa application class already exists.");
        }

        Add(runtime, cls, "isHandlingSendEvent", (nint)(delegate* unmanaged<nint, nint, byte>)&IsHandling, "c@:");
        Add(runtime, cls, "setHandlingSendEvent:", (nint)(delegate* unmanaged<nint, nint, byte, void>)&SetHandling, "v@:c");
        Add(runtime, cls, "sendEvent:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&SendEventNested, "v@:@");
        Add(runtime, cls, "terminate:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Terminate, "v@:@");
        runtime.RegisterClass(cls);
        nint application = runtime.Call(cls, "sharedApplication");
        runtime.Call(application, "setActivationPolicy:", 0);
        runtime.Call(application, "finishLaunching");
        runtime.Call(application, "activateIgnoringOtherApps:", 1);
        _application = application;
    }

    /// <inheritdoc />
    public void AttachCefProtocol()
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint protocol = runtime.Protocol("CefAppProtocol");
        if (protocol != 0)
        {
            _ = runtime.AddProtocol(runtime.Class(ClassName), protocol);
        }
    }

    /// <inheritdoc />
    public Handle CreatePool()
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return new AutoreleasePool(runtime.Call(runtime.Class("NSAutoreleasePool"), "new"));
    }

    /// <inheritdoc />
    public void ReleasePool(Handle pool) => ServiceLookup.Get<IObjectiveCRuntime>().Release(OwnHandles.Pointer<AutoreleasePool>(pool));

    /// <inheritdoc />
    public Handle? NextEvent()
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint distantPast = runtime.Call(runtime.Class("NSDate"), "distantPast");
        nint mode = runtime.NewString("kCFRunLoopDefaultMode");

        // The date and the mode are object references, passed in the same integer registers as the mask.
        nint evt = runtime.Send(_application, runtime.Selector("nextEventMatchingMask:untilDate:inMode:dequeue:"), nuint.MaxValue, unchecked((nuint)distantPast), unchecked((nuint)mode), 1);
        return evt == 0 ? null : new AppKitEvent(evt);
    }

    /// <inheritdoc />
    public void SendEvent(Handle evt) => ServiceLookup.Get<IObjectiveCRuntime>().Call(_application, "sendEvent:", OwnHandles.Pointer<AppKitEvent>(evt));

    /// <inheritdoc />
    public void UpdateWindows() => ServiceLookup.Get<IObjectiveCRuntime>().Call(_application, "updateWindows");

    /// <inheritdoc />
    public IDisposable BeginTimelyActivity(string reason)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint processInfo = runtime.Call(runtime.Class("NSProcessInfo"), "processInfo");
        nint activity = runtime.Send(processInfo, runtime.Selector("beginActivityWithOptions:reason:"), unchecked((nint)TimelyActivityOptions), runtime.NewString(reason));

        // The returned activity is not owned by the caller; it is retained until it ends.
        return new Activity(processInfo, runtime.Call(activity, "retain"));
    }

    /// <summary>Loads AppKit, the one AppKit handle in the process, kept here for the process.</summary>
    internal static void LoadAppKit() => _ = AppKitLibrary.Value;

    /// <summary>Gets the address of one of AppKit's exports, through the one AppKit handle.</summary>
    /// <param name="symbol">The exported symbol.</param>
    /// <returns>Its address.</returns>
    internal static nint AppKitExport(string symbol) => NativeLibrary.GetExport(AppKitLibrary.Value, symbol);

    private static void Add(IObjectiveCRuntime runtime, nint cls, string selector, nint method, string encoding)
    {
        if (!runtime.AddMethod(cls, runtime.Selector(selector), method, encoding))
        {
            throw new InvalidOperationException($"Cannot register Cocoa method {selector}.");
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsHandling(nint self, nint command) => handlingEvent ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static void SetHandling(nint self, nint command, byte value) => handlingEvent = value != 0;

    [UnmanagedCallersOnly]
    private static void Terminate(nint self, nint command, nint sender)
    {
        // Main thread, inside sendEvent:; the registered application is the one whose class this callback belongs to.
        if (ServiceLookup.Get<IAppKitApplication>() is AppKitApplication application)
        {
            application._quitRequested = true;
        }
    }

    [UnmanagedCallersOnly]
    private static void SendEventNested(nint self, nint command, nint evt)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        bool previous = handlingEvent;
        handlingEvent = true;
        runtime.SendSuper(self, runtime.Class("NSApplication"), command, evt);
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
                IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
                _ = runtime.Call(processInfo, "endActivity:", ending);
                runtime.Release(ending);
            }
        }
    }
}
