// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>Makes the DENICE IAudioClient a wrapped render endpoint activates for Chromium; registered in Windows's
/// <c>PlatformServices.Register</c>.</summary>
/// <param name="device">The endpoint id Chromium asked for.</param>
/// <returns>The client, whose lifetime belongs to Chromium's COM reference.</returns>
internal delegate WasapiRedirectedClient RedirectedClientMaker(string device);
