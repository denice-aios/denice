// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>A loaded image whose imports were patched (<see cref="IPulseRedirectionHost.Install"/>), as the audio trace describes it.</summary>
/// <param name="Path">The image's path.</param>
/// <param name="JumpSlotCount">Its JUMP_SLOT relocations.</param>
/// <param name="ImportNames">The imported names that have a JUMP_SLOT.</param>
/// <param name="Layout">The load bias and GNU_RELRO range as text, for the trace only.</param>
/// <param name="PatchNotes">One line per patched slot, in patch order, for the trace only.</param>
public sealed record PatchedImage(string Path, int JumpSlotCount, IReadOnlyCollection<string> ImportNames, string Layout, IReadOnlyList<string> PatchNotes);
