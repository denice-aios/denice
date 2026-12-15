// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// An autorelease pool as <see cref="IAppKitApplication.CreatePool"/> hands it out: the <c>NSAutoreleasePool</c> it pushed,
/// which its holder passes back to <see cref="IAppKitApplication.ReleasePool"/> without reading.
/// </summary>
/// <param name="Value">The <c>NSAutoreleasePool</c>.</param>
internal sealed record AutoreleasePool(nint Value) : Handle<nint>(Value);
