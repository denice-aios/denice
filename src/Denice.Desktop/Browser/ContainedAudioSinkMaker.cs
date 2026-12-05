// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>Makes the contained audio sink of one browser's state; registered, so the sink is made only in Register.</summary>
/// <param name="state">The browser state that keeps a contained failure.</param>
/// <returns>The contained sink.</returns>
internal delegate IPlatformBrowserAudioSink ContainedAudioSinkMaker(BrowserState state);
