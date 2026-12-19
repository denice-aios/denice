// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>
/// A field of a class or struct: a declared field, the hidden field of an auto-property (under the property's name), or the
/// hidden field the compiler keeps a primary-constructor parameter in when the members use it (<see cref="IsCaptured"/>,
/// under the parameter's name).
/// </summary>
/// <param name="Owner">The metadata name of the declaring type.</param>
/// <param name="Name">The field's name.</param>
/// <param name="IsStatic">Whether the field is static.</param>
/// <param name="IsStaticMutable">Whether the field is static mutable state: not readonly, or a readonly mutable collection
/// (a class of System.Collections.Generic or System.Collections.Concurrent).</param>
/// <param name="IsCaptured">Whether it is the hidden field of a captured primary-constructor parameter.</param>
/// <param name="Parts">The metadata names of every type in the field's type tree, joined by <c>;</c>.</param>
/// <param name="Category">What the field holds, judged without the located list (<see cref="FieldKinds"/>).</param>
/// <param name="Native">The one definition of native's two answers for the field's type,
/// <c>&lt;disposability&gt;/&lt;boundary&gt;</c>, each <c>Yes</c>, <c>No</c> or <c>ByWhatIsAssigned</c>.</param>
/// <param name="Denice">The Denice classes and structs (records left out) in the field's type tree, joined by <c>;</c>.</param>
/// <param name="DeniceTypes">The Denice classes and structs, records included, in the field's type tree, joined by
/// <c>;</c>: the types the Resource rule asks about (<see cref="CategoryRules"/>).</param>
/// <param name="Releasable">When whoever holds the field must release what it holds, the native thing in its type as
/// <c>name(kind)</c>; else empty (<see cref="CategoryRules.Releasable"/>).</param>
/// <param name="Site">The file and line of the field's declaration.</param>
internal sealed record FieldTrace(
    string Owner, string Name, bool IsStatic, bool IsStaticMutable, bool IsCaptured, string Parts, string Category, string Native, string Denice, string DeniceTypes, string Releasable, string Site);
