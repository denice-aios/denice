// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The render callback a client of a redirected output unit registered, as the <see cref="IAudioUnitHookTarget"/> is handed
/// it; only <see cref="IAudioToolbox.Render"/> calls it.
/// </summary>
/// <param name="Value">The <c>AURenderCallbackStruct</c>, with a non-zero procedure.</param>
internal sealed record ClientRenderCallback(AudioRenderCallback Value) : Handle<AudioRenderCallback>(Value);
