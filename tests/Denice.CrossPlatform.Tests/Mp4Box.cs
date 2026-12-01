// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>One MP4 box: its four-character type and its body after the header.</summary>
internal sealed record Mp4Box(string Type, ReadOnlyMemory<byte> Body);
