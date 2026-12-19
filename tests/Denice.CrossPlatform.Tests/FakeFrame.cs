// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>An OS-neutral browser frame for tests: a fake shared texture handle that no native code reads.</summary>
/// <param name="Texture">The fake texture handle the frame carries.</param>
internal sealed record FakeFrame(nint Texture) : Handle<nint>(Texture);
