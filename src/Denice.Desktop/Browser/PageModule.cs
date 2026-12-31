// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Denice.Desktop.Browser;

/// <summary>
/// The one fixed Diagnostics browser module (<c>diagnostics-module.js</c>, embedded in this assembly) and the only
/// expressions Denice evaluates with it: the module, then one of its named operations (<see cref="PageOperation"/>) called
/// with JSON arguments. The operation is one of this closed list and the arguments are JSON data, so no script supplies
/// JavaScript or a DevTools method; the module itself refuses any other operation name.
/// </summary>
internal static class PageModule
{
    private const string Resource = "Denice.Desktop.Browser.diagnostics-module.js";

    private static readonly Lazy<string> Source = new(Load);

    /// <summary>Gets the module's operations, by the name the module gives each.</summary>
    internal static IReadOnlyDictionary<PageOperation, string> Operations { get; } = new Dictionary<PageOperation, string>
    {
        [PageOperation.Tone] = "tone",
        [PageOperation.Schedule] = "schedule",
        [PageOperation.Finish] = "finish",
        [PageOperation.Close] = "close",
        [PageOperation.Arm] = "arm",
        [PageOperation.Release] = "release",
        [PageOperation.LeadPrepare] = "leadPrepare",
        [PageOperation.LeadStart] = "leadStart",
        [PageOperation.RecoverWebAudio] = "recoverWebAudio",
    };

    /// <summary>Gets the module's source.</summary>
    internal static string Module => Source.Value;

    /// <summary>
    /// The expression that runs one operation in the page: the module (installed once per page), then its call with the
    /// arguments as a JSON literal.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>The expression, for <c>Runtime.evaluate</c>.</returns>
    internal static string Expression(PageOperation operation, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return Module + "\n;globalThis.__deniceDiagnostics.run(" + JsonSerializer.Serialize(Operations[operation]) + ", " + arguments.ToJsonString() + ");";
    }

    private static string Load()
    {
        using Stream stream = typeof(PageModule).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"Denice is missing its embedded Diagnostics module {Resource}.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
    }
}
