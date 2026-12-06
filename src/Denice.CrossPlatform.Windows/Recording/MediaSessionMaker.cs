// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>Opens the calling thread's balanced COM and Media Foundation session (<see cref="MfNative.OpenSession"/>);
/// registered in Windows's <c>PlatformServices.Register</c>.</summary>
/// <returns>The session, closed on the thread that opened it.</returns>
internal delegate IDisposable MediaSessionMaker();
