// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;

namespace Denice.Desktop.Browser;

/// <summary>The Diagnostics module's answer to one call (<see cref="PageCall"/>), and the page that gave it.</summary>
/// <param name="Value">The answer, as the module returned it by value.</param>
/// <param name="Page">The page's count (<see cref="PageModuleCalls"/>): a press at a point of this answer must be on it.</param>
internal sealed record PageAnswer(JsonObject Value, long Page);
