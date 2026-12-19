// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>
/// One thing the pass found while reading one target OS's projects: a located type, a located implementation, a factory
/// of another shape, or something it could not resolve there. <see cref="Key"/> names the question the fact answers, so a
/// question left unresolved on one OS and answered on another is reported only as answered.
/// </summary>
/// <param name="Assembly">The assembly the fact is about, or <c>-</c> for a project that did not load.</param>
/// <param name="Site">Where the question is asked: the registration's file and line, or the project file.</param>
/// <param name="Kind">What is asked: <c>located</c>, <c>implementation</c>, <c>other</c> or <c>load</c>.</param>
/// <param name="Text">The answer (a type's metadata name, or why the factory has another shape), or why there is none.</param>
/// <param name="Resolved">Whether the question was answered.</param>
internal sealed record Fact(string Assembly, string Site, string Kind, string Text, bool Resolved)
{
    /// <summary>Gets the question the fact answers: the assembly, the site and the kind.</summary>
    internal (string Assembly, string Site, string Kind) Key => (Assembly, Site, Kind);

    /// <summary>
    /// Gets the line the output file holds for the fact: the assembly, the kind, and the text, tab-separated; an
    /// unanswered question is written as kind <c>unresolved</c>, naming its kind and site.
    /// </summary>
    internal string Line => Resolved ? $"{Assembly}\t{Kind}\t{Text}" : $"{Assembly}\tunresolved\t{Kind} at {Site}: {Text}";
}
