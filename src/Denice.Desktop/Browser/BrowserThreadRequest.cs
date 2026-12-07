// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>
/// A request made from any thread that waits for the browser's thread: <see cref="CefPlatformBrowser"/> takes it in its
/// pump. Asking again before it is taken is the same one request. Thread-safe.
/// </summary>
internal abstract class BrowserThreadRequest
{
    private int _asked;

    /// <summary>Asks; the request waits until the browser takes it.</summary>
    internal void Ask() => Volatile.Write(ref _asked, 1);

    /// <summary>Takes the request.</summary>
    /// <returns>Whether it was asked; it is then no longer waiting.</returns>
    internal bool Take() => Interlocked.Exchange(ref _asked, 0) == 1;
}
