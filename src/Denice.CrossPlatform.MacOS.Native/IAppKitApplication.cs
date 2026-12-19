// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The DENICE Cocoa application and its event loop as the desktop drives it on the main thread: the one owner of AppKit's
/// <c>NSApplication</c> family in the native owner table (core-layering design §2, absorbing the former
/// <c>ICocoaEventLoop</c>). It owns the application subclass that implements the CefAppProtocol send-event nesting
/// contract with <c>[UnmanagedCallersOnly]</c> methods, so the desktop's frame loop reaches AppKit only through this, and its
/// pacing, timeouts and error handling run against a fake off the main thread.
/// </summary>
public interface IAppKitApplication
{
    /// <summary>Gets a value indicating whether Cocoa requested application termination.</summary>
    bool QuitRequested { get; }

    /// <summary>
    /// Registers the Cocoa application subclass and starts the main application, on the main thread, before any other
    /// member reaches the application. Only the first call does anything: a window that opens again finds it started.
    /// </summary>
    void Start();

    /// <summary>Attaches the CEF application protocol to the subclass, after CEF's framework registers the protocol object.</summary>
    void AttachCefProtocol();

    /// <summary>Pushes a new autorelease pool.</summary>
    /// <returns>The pool, which only <see cref="ReleasePool"/> reads.</returns>
    Handle CreatePool();

    /// <summary>Drains and releases an autorelease pool.</summary>
    /// <param name="pool">The pool from <see cref="CreatePool"/>.</param>
    void ReleasePool(Handle pool);

    /// <summary>Lets the application update its windows after a batch of events.</summary>
    void UpdateWindows();

    /// <summary>
    /// Tells macOS that the application's work is user-initiated and latency-critical (an <c>NSProcessInfo</c>
    /// activity), so the system does not slow its timers (App Nap) while it runs, even when it is not in front. It does
    /// not keep the Mac from idle sleep.
    /// </summary>
    /// <param name="reason">The reason macOS records for the activity.</param>
    /// <returns>The activity; disposing it ends the activity.</returns>
    IDisposable BeginTimelyActivity(string reason);

    /// <summary>Takes the next pending event without waiting; running the main run loop also drains the main dispatch queue.</summary>
    /// <returns>The event, which only this assembly reads, or <see langword="null"/> when none is pending.</returns>
    Handle? NextEvent();

    /// <summary>Dispatches an event through the application.</summary>
    /// <param name="evt">The event from <see cref="NextEvent"/>.</param>
    void SendEvent(Handle evt);
}
