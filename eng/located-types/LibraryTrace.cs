// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>
/// A type from a package (a library) that a production field holds, as the analyzers' one definition of native reads it
/// (<c>NativeDefinition</c>): its kind, both answers, and the checks that found something, each with what it was read from.
/// </summary>
/// <param name="Type">Its metadata name.</param>
/// <param name="Package">The package its assembly came from.</param>
/// <param name="Kind">Its kind (<c>NativeKind</c>).</param>
/// <param name="Disposability">Whether whoever holds it must release it: <c>Yes</c>, <c>No</c> or <c>ByWhatIsAssigned</c>.</param>
/// <param name="Boundary">Whether native code sees or calls it: <c>Yes</c>, <c>No</c> or <c>ByWhatIsAssigned</c>.</param>
/// <param name="Read">The checks that found something, each with its source, joined by <c>;</c>.</param>
internal sealed record LibraryTrace(string Type, string Package, string Kind, string Disposability, string Boundary, string Read);
