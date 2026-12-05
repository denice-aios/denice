// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>Makes the source the mixer pulls for one redirected stream; registered, so the source is made only in Register.</summary>
/// <param name="stream">The stream's state.</param>
/// <returns>The source.</returns>
internal delegate IRedirectedSource RedirectedSourceMaker(RedirectedStream stream);
