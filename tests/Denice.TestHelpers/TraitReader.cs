// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Denice.TestHelpers;

/// <summary>
/// A test method's xUnit traits, as xUnit 2 gives them to the test runner, so a test filter (<c>Category!=GpuHardware</c>)
/// can be evaluated against the test catalog (<see cref="TestCatalog"/>) as the runner evaluates it. Like xUnit's
/// <c>XunitTestCase</c>, it reads every trait attribute (an attribute implementing <see cref="ITraitAttribute"/>) on the
/// test assembly, the test method and the test class, and asks the discoverer the attribute names in its
/// <see cref="TraitDiscovererAttribute"/> for the attribute's traits: <c>[Trait]</c>, <see cref="UnstableAttribute"/>,
/// <see cref="ChecksAttribute"/> and any other. An attribute whose discoverer cannot be found gives no trait, as in xUnit.
/// </summary>
internal static class TraitReader
{
    /// <summary>Gets a test method's traits: each name (as xUnit compares them, ignoring case) with its values, sorted.</summary>
    /// <param name="type">The class xUnit runs the method in.</param>
    /// <param name="method">The test method.</param>
    /// <returns>The traits, by name.</returns>
    internal static SortedDictionary<string, string[]> Of(Type type, MethodInfo method)
    {
        var traits = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<CustomAttributeData> attributes = type.Assembly.GetCustomAttributesData()
            .Concat(method.GetCustomAttributesData())
            .Concat(type.GetCustomAttributesData())
            .Where(attribute => typeof(ITraitAttribute).IsAssignableFrom(attribute.AttributeType));
        foreach (CustomAttributeData attribute in attributes)
        {
            foreach (KeyValuePair<string, string> trait in Discoverer(attribute.AttributeType)?.GetTraits(new Info(attribute)) ?? [])
            {
                if (!traits.TryGetValue(trait.Key, out SortedSet<string>? values))
                {
                    traits[trait.Key] = values = new SortedSet<string>(StringComparer.Ordinal);
                }

                values.Add(trait.Value);
            }
        }

        return new SortedDictionary<string, string[]>(traits.ToDictionary(trait => trait.Key, trait => trait.Value.ToArray(), StringComparer.Ordinal), StringComparer.Ordinal);
    }

    // The discoverer a trait attribute's TraitDiscovererAttribute names, by type name and assembly name; null when it names
    // none or the type cannot be loaded.
    private static ITraitDiscoverer? Discoverer(Type attribute)
    {
        CustomAttributeData? names = attribute.GetCustomAttributesData().FirstOrDefault(data => data.AttributeType == typeof(TraitDiscovererAttribute));
        Type? discoverer = names?.ConstructorArguments switch
        {
            [{ Value: string typeName }, { Value: string assemblyName }] => Type.GetType(typeName + ", " + assemblyName, throwOnError: false),
            [{ Value: Type type }] => type,
            _ => null,
        };
        return discoverer is null ? null : Activator.CreateInstance(discoverer) as ITraitDiscoverer;
    }

    // The attribute as a discoverer reads it: its constructor arguments, its named arguments and the attributes on its type.
    private sealed class Info(CustomAttributeData data) : IAttributeInfo
    {
        public IEnumerable<object?> GetConstructorArguments() => data.ConstructorArguments.Select(Value);

        public IEnumerable<IAttributeInfo> GetCustomAttributes(string assemblyQualifiedAttributeTypeName)
        {
            Type? wanted = Type.GetType(assemblyQualifiedAttributeTypeName, throwOnError: false);
            return wanted is null
                ? []
                : data.AttributeType.GetCustomAttributesData().Where(attribute => wanted.IsAssignableFrom(attribute.AttributeType)).Select(attribute => new Info(attribute));
        }

        public TValue GetNamedArgument<TValue>(string argumentName)
        {
            CustomAttributeNamedArgument? named = data.NamedArguments.Cast<CustomAttributeNamedArgument?>().FirstOrDefault(argument => string.Equals(argument!.Value.MemberName, argumentName, StringComparison.Ordinal));
            return named is { } found ? (TValue)Value(found.TypedValue)! : default!;
        }

        // An argument's value; an array argument as an object array, as xUnit's own reflection wrapper gives it.
        private static object? Value(CustomAttributeTypedArgument argument) =>
            argument.Value is ReadOnlyCollection<CustomAttributeTypedArgument> items ? items.Select(Value).ToArray() : argument.Value;
    }
}
