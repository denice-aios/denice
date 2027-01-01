// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.LocatedTypes;

/// <summary>A registration, for one class it reaches.</summary>
/// <param name="Form"><c>Shared</c>, <c>Each</c> or <c>Add</c>.</param>
/// <param name="Shape">How the factory gives its result: <c>new</c>, <c>alias</c> (another service, got from the
/// resolver), <c>maker</c> (a lambda that makes the class with <c>new</c>), <c>choice</c> (a conditional or switch with a
/// <c>new</c> in a branch), <c>method-group</c> (a member of the class) or <see cref="Other"/>.</param>
/// <param name="Located">The metadata name of the registration's <c>T</c>.</param>
/// <param name="Class">The metadata name of the class reached, or <see cref="NoClass"/>.</param>
/// <param name="Site">The file and line of the registration.</param>
internal sealed record RegistrationTrace(string Form, string Shape, string Located, string Class, string Site)
{
    /// <summary>The shape of a factory that reaches no class.</summary>
    internal const string Other = "other";

    /// <summary>The class of a registration that reaches none.</summary>
    internal const string NoClass = "-";
}
