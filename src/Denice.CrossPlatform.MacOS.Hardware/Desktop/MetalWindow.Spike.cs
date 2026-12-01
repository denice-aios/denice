// Copyright (c) Denice.ai. All rights reserved.

// SPIKE (throwaway): the browser display spike's native helpers. Input is posted as NSEvents into this app's own Cocoa
// event queue, so it travels the same path a real event does from NSApp's queue on (nextEvent -> MacGpuWindow.HandleEvent
// -> the display's hit test -> CEF). It never touches the user's own mouse or keyboard.
#pragma warning disable

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Hardware.Desktop;

internal sealed partial class MetalWindow
{
    /// <summary>Posts a mouse event (NSEventType 1 down, 2 up, 5 moved) at a window point (points, bottom-left origin).</summary>
    public void PostMouse(double x, double y, int type)
    {
        nint evt = MouseEvent(objc_getClass("NSEvent"), sel_registerName("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"), (nuint)type, new Point(x, y), 0, Uptime(), WindowNumber(), 0, 0, type == 5 ? 0 : 1, type == 1 ? 1f : 0f);
        Post(evt);
    }

    /// <summary>Posts a key event (NSEventType 10 down, 11 up).</summary>
    public void PostKey(bool down, ushort keyCode, string characters, string unmodified, nuint flags)
    {
        nint evt = KeyEvent(objc_getClass("NSEvent"), sel_registerName("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"), down ? 10u : 11u, new Point(0, 0), flags, Uptime(), WindowNumber(), 0, Runtime.NewString(characters), Runtime.NewString(unmodified), 0, keyCode);
        Post(evt);
    }

    /// <summary>Reads a key event's code, characters and modifier flags.</summary>
    public (int KeyCode, string Characters, string Unmodified, int Flags) KeyInfo(nint evt) =>
        ((int)(ushort)Runtime.Call(evt, "keyCode"), Runtime.ReadString(Runtime.Call(evt, "characters")) ?? string.Empty, Runtime.ReadString(Runtime.Call(evt, "charactersIgnoringModifiers")) ?? string.Empty, (int)Runtime.Call(evt, "modifierFlags"));

    /// <summary>Sets NSApp's appearance: "light" (Aqua), "dark" (DarkAqua), or anything else to follow macOS.</summary>
    public void SetAppearance(string mode)
    {
        nint appearance = mode switch
        {
            "light" => Runtime.Call(Runtime.Class("NSAppearance"), "appearanceNamed:", Runtime.NewString("NSAppearanceNameAqua")),
            "dark" => Runtime.Call(Runtime.Class("NSAppearance"), "appearanceNamed:", Runtime.NewString("NSAppearanceNameDarkAqua")),
            _ => 0,
        };
        Runtime.Call(Runtime.Call(Runtime.Class("NSApplication"), "sharedApplication"), "setAppearance:", appearance);
    }

    private nint WindowNumber() => Runtime.Call(_window.DangerousGetHandle(), "windowNumber");

    private static double Uptime() => Environment.TickCount64 / 1000.0;

    private static void Post(nint evt)
    {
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
    private static extern nint KeyEvent(nint receiver, nint selector, nuint type, Point location, nuint flags, double timestamp, nint windowNumber, nint context, nint characters, nint unmodified, byte isARepeat, ushort keyCode);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void PostEvent(nint receiver, nint selector, nint evt, byte atStart);
}
