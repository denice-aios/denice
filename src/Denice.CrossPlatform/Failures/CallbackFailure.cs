// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Failures;

/// <summary>One recorded native callback failure.</summary>
/// <param name="Site">The callback site.</param>
/// <param name="Exception">The failure, with its stack when it was thrown.</param>
/// <param name="Expected">Whether the failure's type is one the site documents.</param>
internal sealed record CallbackFailure(CallbackSite Site, Exception Exception, bool Expected)
{
    /// <summary>Gets the failure's type name.</summary>
    internal string Type => Exception.GetType().FullName ?? Exception.GetType().Name;

    /// <summary>
    /// Gets the failure as one line: an expected failure's own message, and for an unexpected one also its site and type.
    /// </summary>
    internal string Message => Expected ? Exception.Message : $"Unexpected {Type} at the {Site} callback: {Exception.Message}";
}
