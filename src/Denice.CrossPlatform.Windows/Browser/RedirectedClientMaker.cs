// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>Makes the mixer side of the DENICE IAudioClient a wrapped render endpoint activates for Chromium; registered in
/// Windows's <c>PlatformServices.Register</c>.</summary>
/// <param name="device">The endpoint id Chromium asked for.</param>
/// <returns>The client, held by the native COM object Chromium's reference owns.</returns>
internal delegate WasapiRedirectedClient RedirectedClientMaker(string device);
