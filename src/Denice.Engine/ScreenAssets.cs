// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using System.Text;

namespace Denice.Engine;

/// <summary>
/// The screen's bundled files (Screen/**, embedded in this assembly): the one control library built from the decided
/// design (components.css, layout.js, components.js), the layout numbers (layout-data.json, which the desktop also embeds
/// to draw the orb before any page reports its slot) given to the page as layout-data.js, what a page reports to the host
/// (host.js), the page's end of the typed message channel (channel.js), the screen itself (screen.js) and the logos the
/// Diagnostics cards and the credits show (icons/os/*.svg, icons/cpu/*.svg). The application page loads them from the
/// server at /screen/{name}; the startup page, which must load without the server, carries the ones it needs inline.
/// </summary>
internal static class ScreenAssets
{
    /// <summary>The tokens and the one stylesheet of every component.</summary>
    internal const string ComponentsCss = "components.css";

    /// <summary>The layout numbers, given to the page as <c>window.DeniceLayoutData</c>; layout.js reads them.</summary>
    internal const string LayoutDataJs = "layout-data.js";

    /// <summary>The one layout function and the tokens it reads.</summary>
    internal const string LayoutJs = "layout.js";

    /// <summary>The page-to-host reports: where the host draws the orb.</summary>
    internal const string HostJs = "host.js";

    /// <summary>The page's end of the typed, versioned message channel with the core.</summary>
    internal const string ChannelJs = "channel.js";

    /// <summary>The component library.</summary>
    internal const string ComponentsJs = "components.js";

    /// <summary>The screen: None at start, Golden Right with the Diagnostics display while Diagnostics is on.</summary>
    internal const string ScreenJs = "screen.js";

    private const string ResourcePrefix = "Denice.Engine.Screen.";

    /// <summary>The layout numbers' one file, embedded here and in the desktop; the page gets it as layout-data.js.</summary>
    private const string LayoutDataJson = "layout-data.json";

    /// <summary>Each served file type: its extension and its content type.</summary>
    private static readonly FrozenDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".svg"] = "image/svg+xml; charset=utf-8",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> Files = CreateFiles();

    /// <summary>Gets every bundled file's name, as the page requests it under /screen/.</summary>
    internal static IReadOnlyCollection<string> Names => Files.Keys;

    /// <summary>Gets a bundled file's text.</summary>
    /// <param name="name">The file's name, one of this class's names.</param>
    /// <returns>The file's text.</returns>
    /// <exception cref="KeyNotFoundException">The name is not a bundled file.</exception>
    internal static string Text(string name) => Files[name];

    /// <summary>Finds a bundled file and its content type.</summary>
    /// <param name="name">The requested name: a file name, or a path under the screen's folder such as icons/os/apple.svg.</param>
    /// <param name="text">The file's text, or empty when there is no such file.</param>
    /// <param name="contentType">The file's content type, or empty when there is no such file.</param>
    /// <returns><see langword="true"/> when the name is a bundled file.</returns>
    internal static bool TryFind(string name, out string text, out string contentType)
    {
        if (!Files.TryGetValue(name, out string? found))
        {
            text = string.Empty;
            contentType = string.Empty;
            return false;
        }

        text = found;
        contentType = ContentType(name);
        return true;
    }

    /// <summary>Gets a bundled file's content type, from its extension.</summary>
    /// <param name="name">The file's name.</param>
    /// <returns>The content type.</returns>
    /// <exception cref="InvalidOperationException">The file's type is not one the screen serves.</exception>
    internal static string ContentType(string name) =>
        ContentTypes.TryGetValue(Path.GetExtension(name), out string? type)
            ? type
            : throw new InvalidOperationException($"Denice does not serve the screen file type of {name}.");

    /// <summary>Loads every embedded screen file under the name the page requests it by; the layout numbers' JSON becomes layout-data.js.</summary>
    private static FrozenDictionary<string, string> CreateFiles()
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal);
        foreach (string resource in typeof(ScreenAssets).Assembly.GetManifestResourceNames()
            .Where(resource => resource.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            string name = resource[ResourcePrefix.Length..].Replace('\\', '/');
            string text = Load(resource);
            if (string.Equals(name, LayoutDataJson, StringComparison.Ordinal))
            {
                files.Add(LayoutDataJs, "window.DeniceLayoutData = " + text.Trim() + ";\n");
            }
            else
            {
                files.Add(name, text);
            }
        }

        return files.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string Load(string resource)
    {
        using Stream stream = typeof(ScreenAssets).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Denice is missing its embedded screen file {resource}.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
