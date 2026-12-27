// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.Desktop.Browser;

/// <summary>
/// The application page's revision, carried in the page's own address (<c>?revision=N</c>): the page reads it and reports
/// it with its screen connection, and the browser reads it to know which revision the page it shows belongs to. Revisions
/// start at 1; 0 is no application page (the startup page, or none).
/// </summary>
internal static class ApplicationPageRevision
{
    private const string Query = "revision=";

    /// <summary>The application page's address for a revision the supervisor published.</summary>
    /// <param name="address">The ready server's address.</param>
    /// <param name="revision">The published revision.</param>
    /// <returns>The address the browser shows.</returns>
    internal static Uri Of(Uri address, long revision) =>
        new UriBuilder(address) { Query = string.Create(CultureInfo.InvariantCulture, $"{Query}{revision}") }.Uri;

    /// <summary>The application-page revision an address carries.</summary>
    /// <param name="url">The address, or <see langword="null"/>.</param>
    /// <returns>The revision, or 0 when the address is not an application page's.</returns>
    internal static long In(Uri? url) =>
        url is { IsAbsoluteUri: true, Query: ['?', .. string query] }
        && query.StartsWith(Query, StringComparison.Ordinal)
        && long.TryParse(query.AsSpan(Query.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long revision)
            ? revision
            : 0;
}
