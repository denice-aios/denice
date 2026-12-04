// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine;

/// <summary>
/// The bundled desktop page: the screen (<see cref="ScreenAssets"/>), built only from the shared components. Its
/// transparent background shows the native GPU scene, and the GPU orb is drawn where the page's orb slot reports.
/// </summary>
internal static class ApplicationPage
{
    /// <summary>The path the screen's bundled files are served under.</summary>
    internal const string ScreenPath = "/screen/";

    /// <summary>The complete bundled HTML document.</summary>
    internal const string Html = $$"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>DENICE</title>
          <link rel="stylesheet" href="{{ScreenPath}}{{ScreenAssets.ComponentsCss}}">
          <style>html, body { margin: 0; width: 100%; height: 100%; background: transparent; overflow: hidden; }</style>
        </head>
        <body>
          <script src="{{ScreenPath}}{{ScreenAssets.LayoutDataJs}}"></script>
          <script src="{{ScreenPath}}{{ScreenAssets.LayoutJs}}"></script>
          <script src="{{ScreenPath}}{{ScreenAssets.HostJs}}"></script>
          <script src="{{ScreenPath}}{{ScreenAssets.ChannelJs}}"></script>
          <script src="{{ScreenPath}}{{ScreenAssets.ComponentsJs}}"></script>
          <script src="{{ScreenPath}}{{ScreenAssets.ScreenJs}}"></script>
        </body>
        </html>
        """;
}
