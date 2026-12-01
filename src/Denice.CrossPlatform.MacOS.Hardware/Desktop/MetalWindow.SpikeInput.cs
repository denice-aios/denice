// Copyright (c) Denice.ai. All rights reserved.

// SPIKE (throwaway, issue #85): posts a mouse NSEvent into this app's own Cocoa event queue, so it travels the same path a
// real click does from NSApp's queue on (nextEvent -> MacGpuWindow.HandleEvent -> hit test -> CEF). Used only when the
// screen is locked and macOS delivers no hardware click to any app.
#pragma warning disable

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

internal sealed partial class MetalWindow
{
    /// <summary>Posts a left mouse down or up at a point in window coordinates (points, bottom-left origin).</summary>
    public void PostMouse(double x, double y, bool up)
    {
        nint window = _window.DangerousGetHandle();
        nint number = Runtime.Call(window, "windowNumber");
        nint cls = objc_getClass("NSEvent");
        nint evt = MouseEvent(cls, sel_registerName("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"), (nuint)(up ? 2 : 1), new Point(x, y), 0, 0, number, 0, 0, 1, up ? 0f : 1f);
        nint app = Runtime.Call(objc_getClass("NSApplication"), "sharedApplication");
        PostEvent(app, sel_registerName("postEvent:atStart:"), evt, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Point(double X, double Y);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint objc_getClass(string name);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint sel_registerName(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint MouseEvent(nint receiver, nint selector, nuint type, Point location, nuint flags, double timestamp, nint windowNumber, nint context, nint eventNumber, nint clickCount, float pressure);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void PostEvent(nint receiver, nint selector, nint evt, byte atStart);
}
