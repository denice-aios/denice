// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>A settings watch as <see cref="IX11Settings.OpenWatch"/> hands it out.</summary>
/// <param name="Value">The watch's state.</param>
internal sealed record X11SettingsWatch(X11SettingsState Value) : Handle<X11SettingsState>(Value);
