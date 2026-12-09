// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The Mac's accessibility display options as AppKit's <c>NSWorkspace</c> gives them: the one owner of AppKit's
/// <c>NSWorkspace</c> family in the native owner table. It reads whether Reduce Motion is on (System Settings,
/// Accessibility, Display) and observes their change notification, whose block only calls the
/// <see cref="IAccessibilityDisplayTarget"/>.
/// </summary>
internal interface IAccessibilityDisplay
{
    /// <summary>Reads <c>NSWorkspace.sharedWorkspace.accessibilityDisplayShouldReduceMotion</c>.</summary>
    /// <returns><see langword="true"/> when the Mac's Reduce Motion setting is on.</returns>
    bool ShouldReduceMotion();

    /// <summary>
    /// Observes <c>NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification</c> on the workspace's notification center
    /// for the rest of the process. The center calls the target on the thread that posts it, the main thread.
    /// </summary>
    /// <param name="target">What the notification is reported to.</param>
    /// <exception cref="InvalidOperationException">The options are already observed in this process.</exception>
    void Observe(IAccessibilityDisplayTarget target);
}
