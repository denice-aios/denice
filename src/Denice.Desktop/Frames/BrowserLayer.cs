// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>The browser layer an accelerated frame belongs to.</summary>
internal enum BrowserLayer
{
    /// <summary>The page, which covers the whole scene.</summary>
    Page,

    /// <summary>The popup (a select list, for example), drawn over the page at its own rectangle.</summary>
    Popup,
}
