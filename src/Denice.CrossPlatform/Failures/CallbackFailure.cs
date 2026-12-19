// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Failures;

/// <summary>One recorded native callback failure.</summary>
public sealed record CallbackFailure
{
    /// <summary>Initializes a new instance of the <see cref="CallbackFailure"/> class.</summary>
    /// <param name="site">The callback site.</param>
    /// <param name="exception">The failure, with its stack when it was thrown.</param>
    /// <param name="expected">Whether the failure's type is one the site documents.</param>
    internal CallbackFailure(CallbackSite site, Exception exception, bool expected)
    {
        Site = site;
        Exception = exception;
        Expected = expected;
    }

    /// <summary>
    /// Gets the failure as one line: an expected failure's own message, and for an unexpected one also its site and type.
    /// </summary>
    public string Message => Expected ? Exception.Message : $"Unexpected {Type} at the {Site} callback: {Exception.Message}";

    /// <summary>Gets the callback site.</summary>
    internal CallbackSite Site { get; }

    /// <summary>Gets the failure, with its stack when it was thrown.</summary>
    internal Exception Exception { get; }

    /// <summary>Gets a value indicating whether the failure's type is one the site documents.</summary>
    internal bool Expected { get; }

    /// <summary>Gets the failure's type name.</summary>
    internal string Type => Exception.GetType().FullName ?? Exception.GetType().Name;
}
