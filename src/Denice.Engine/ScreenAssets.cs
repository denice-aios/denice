// Copyright (c) Denice.ai. All rights reserved.

using System.Text;

namespace Denice.Engine;

/// <summary>
/// The screen's bundled files (Screen/*, embedded in this assembly): the one control library built from the decided
/// design (components.css, layout.js, components.js), the layout numbers (layout-data.json, which the desktop also embeds
/// to draw the orb before any page reports its slot) given to the page as layout-data.js, what a page reports to the host
/// (host.js) and the screen itself (screen.js). The application page loads them from the server at /screen/{name}; the
/// startup page, which must load without the server, carries the ones it needs inline.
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

    /// <summary>The component library.</summary>
    internal const string ComponentsJs = "components.js";

    /// <summary>The screen: None at start, Golden Right with the empty Diagnostics display while Diagnostics is on.</summary>
    internal const string ScreenJs = "screen.js";

    /// <summary>The layout numbers' one file, embedded here and in the desktop.</summary>
    private const string LayoutDataJson = "layout-data.json";

    private static readonly Dictionary<string, string> Files = CreateFiles();

    /// <summary>Gets a bundled file's text.</summary>
    /// <param name="name">The file's name, one of this class's names.</param>
    /// <returns>The file's text.</returns>
    /// <exception cref="KeyNotFoundException">The name is not a bundled file.</exception>
    internal static string Text(string name) => Files[name];

    /// <summary>Finds a bundled file and its content type.</summary>
    /// <param name="name">The requested name.</param>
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
        contentType = name.EndsWith(".css", StringComparison.Ordinal) ? "text/css; charset=utf-8" : "text/javascript; charset=utf-8";
        return true;
    }

    private static Dictionary<string, string> CreateFiles()
    {
        Dictionary<string, string> files = new[] { ComponentsCss, LayoutJs, HostJs, ComponentsJs, ScreenJs }
            .ToDictionary(name => name, Load, StringComparer.Ordinal);
        files.Add(LayoutDataJs, "window.DeniceLayoutData = " + Load(LayoutDataJson).Trim() + ";\n");
        return files;
    }

    private static string Load(string name)
    {
        string resource = "Denice.Engine.Screen." + name;
        using Stream stream = typeof(ScreenAssets).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Denice is missing its embedded screen file {resource}.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
