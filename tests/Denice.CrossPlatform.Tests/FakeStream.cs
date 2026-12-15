// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Tests;

/// <summary>An OS-neutral native stream for tests of the audio trace: a fake stream pointer that no native code reads.</summary>
/// <param name="Value">The fake stream pointer.</param>
internal sealed record FakeStream(nint Value) : Handle<nint>(Value);
