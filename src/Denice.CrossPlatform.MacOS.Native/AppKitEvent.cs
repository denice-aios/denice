// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// A Cocoa event as <see cref="IAppKitApplication.NextEvent"/> hands it out: the <c>NSEvent</c> it dequeued, which its
/// holder passes back to <see cref="IAppKitApplication.SendEvent"/> and to the Metal window's event readers without
/// reading.
/// </summary>
/// <param name="Value">The <c>NSEvent</c>.</param>
internal sealed record AppKitEvent(nint Value) : Handle<nint>(Value);
