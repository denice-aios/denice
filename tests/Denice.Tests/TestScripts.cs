// Copyright (c) Denice.ai. All rights reserved.

using System.Text;

namespace Denice.Tests;

/// <summary>The diagnostics scripts the tests read and run, written the way the script-language page writes them.</summary>
internal static class TestScripts
{
    /// <summary>The script's first line.</summary>
    internal const string Language = "language: denice-script/1";

    /// <summary>Gets "Your script" from the script-language page: show the OS, show the chip, end.</summary>
    internal static string YourScript { get; } = Lines(
        Language,
        "run:",
        "  - call:",
        "      action: diagnostics.show",
        "      with: { card: os }",
        "  - call:",
        "      action: diagnostics.show",
        "      with: { card: cpu }",
        "  - end:");

    /// <summary>
    /// Reads a shipped diagnostics script itself, embedded in this assembly by its file name (Denice.Tests.csproj), so a
    /// test runs the script Denice ships rather than a copy.
    /// </summary>
    /// <param name="name">The script's file name, such as <c>graphics-crash.yaml</c>.</param>
    /// <returns>The script's text.</returns>
    internal static string Shipped(string name)
    {
        string resource = "Denice.Tests.Diagnostics." + name;
        using Stream stream = typeof(TestScripts).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Denice.Tests is missing its embedded script {resource}.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>Joins lines into a document.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The document.</returns>
    internal static string Lines(params string[] lines) => string.Join("\n", lines);

    /// <summary>
    /// Writes a script whose run holds the given lines, indented under <c>run:</c>: the first run line is line 3.
    /// </summary>
    /// <param name="run">The run's lines, each starting with its list item or its own indentation.</param>
    /// <returns>The script.</returns>
    internal static string Script(params string[] run) => Lines([Language, "run:", .. run.Select(line => "  " + line)]);
}
