// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>Cocoa application implementing the CefAppProtocol send-event nesting contract.</summary>
[SuppressMessage("Security", "S6640", Justification = "UnmanagedCallersOnly callbacks are registered with the Objective-C runtime using stable unmanaged function pointers.")]
internal static unsafe class MacApplication
{
    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;
    private static bool _handlingEvent;
    private static bool _quit;

    /// <summary>Gets a value indicating whether Cocoa requested application termination.</summary>
    internal static bool QuitRequested => _quit;

    /// <summary>Registers the Cocoa application subclass and initializes the main application.</summary>
    /// <returns>The created object or native operation result.</returns>
    internal static nint Create()
    {
        NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        nint cls = Runtime.AllocateClass(Runtime.Class("NSApplication"), "DeniceApplication");
        if (cls == 0)
        {
            throw new InvalidOperationException("The DENICE Cocoa application class already exists.");
        }

        Add(cls, "isHandlingSendEvent", (nint)(delegate* unmanaged<nint, nint, byte>)&IsHandling, "c@:");
        Add(cls, "setHandlingSendEvent:", (nint)(delegate* unmanaged<nint, nint, byte, void>)&SetHandling, "v@:c");
        Add(cls, "sendEvent:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&SendEvent, "v@:@");
        Add(cls, "terminate:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Terminate, "v@:@");
        Runtime.RegisterClass(cls);
        nint app = Runtime.Call(cls, "sharedApplication");
        Runtime.Call(app, "setActivationPolicy:", 0);
        Runtime.Call(app, "finishLaunching");
        Runtime.Call(app, "activateIgnoringOtherApps:", 1);
        return app;
    }

    /// <summary>Takes the next pending Cocoa event without waiting; running the main run loop also drains the main dispatch queue.</summary>
    /// <param name="app">The application.</param>
    /// <returns>The event, or zero when none is pending.</returns>
    internal static nint NextEvent(nint app)
    {
        nint distantPast = Runtime.Call(Runtime.Class("NSDate"), "distantPast");
        nint mode = Runtime.NewString("kCFRunLoopDefaultMode");

        // The date and the mode are object references, passed in the same integer registers as the mask.
        return Runtime.Send(app, Runtime.Selector("nextEventMatchingMask:untilDate:inMode:dequeue:"), nuint.MaxValue, unchecked((nuint)distantPast), unchecked((nuint)mode), 1);
    }

    /// <summary>Attaches the CEF protocol after its framework registers the native protocol object.</summary>
    internal static void AttachCefProtocol()
    {
        nint protocol = Runtime.Protocol("CefAppProtocol");
        if (protocol != 0)
        {
            _ = Runtime.AddProtocol(Runtime.Class("DeniceApplication"), protocol);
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
    private static byte IsHandling(nint self, nint command) => _handlingEvent ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static void SetHandling(nint self, nint command, byte value) => _handlingEvent = value != 0;

    [UnmanagedCallersOnly]
    private static void Terminate(nint self, nint command, nint sender) => _quit = true;

    [UnmanagedCallersOnly]
    private static void SendEvent(nint self, nint command, nint evt)
    {
        bool previous = _handlingEvent;
        _handlingEvent = true;
        Runtime.SendSuper(self, Runtime.Class("NSApplication"), command, evt);
        _handlingEvent = previous;
    }
}
