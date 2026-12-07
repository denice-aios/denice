// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;

namespace Denice.Engine;

/// <summary>The shapes run-output lines share: a free text quoted so a line stays one line and reads back as JSON text.</summary>
public static class RunOutputText
{
    /// <summary>Quotes a text for a run-output line, such as <c>reason="the GPU process ended"</c>.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The text in double quotes, escaped as JSON.</returns>
    public static string Quoted(string text) => "\"" + JsonEncodedText.Encode(text).ToString() + "\"";
}
