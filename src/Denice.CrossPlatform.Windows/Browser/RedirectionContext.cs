// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>What the static import replacements of the Windows browser-audio redirection need: the started mixer and the injected clock.</summary>
/// <param name="Mixer">The mixer core.</param>
/// <param name="Clock">The clock.</param>
internal sealed record RedirectionContext(MixerCore Mixer, TimeProvider Clock);
