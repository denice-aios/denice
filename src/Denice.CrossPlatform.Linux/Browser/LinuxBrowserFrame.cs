// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>One CEF paint callback's Linux frame: its borrowed DMA-BUF native pixmap, made for that callback only.</summary>
/// <param name="Value">The borrowed native pixmap.</param>
internal sealed record LinuxBrowserFrame(DmaBuffer Value) : Handle<DmaBuffer>(Value);
