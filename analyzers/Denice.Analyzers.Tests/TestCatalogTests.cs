// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using Denice.TestHelpers;
using Xunit;
using Xunit.Sdk;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The test catalog (<see cref="TestCatalog"/>) the shared entry point writes for <c>test-catalog</c>: each test method
/// with its class, Fact or Theory, its Checks monikers, its RenamedFrom name, where a Theory's cases come from and its
/// Unstable causes; and the trait xUnit sees for each Checks moniker. The catalogued classes are built at run time, so xUnit never runs them and this assembly's own
/// catalog stays the real one. Here because this project is the one test project whose files this change could touch;
/// the catalog lives beside the Unstable listing in Denice.TestHelpers.
/// </summary>
public sealed class TestCatalogTests
{
    private static readonly Type[] OneString = [typeof(string)];

    [Fact]
    public void AFactIsCataloguedWithItsMonikersSortedOnce()
    {
        Type tests = Catalogued(("Restores", [Attribute<FactAttribute>(), Checks("tabs-r3"), Checks("tabs-r1"), Checks("tabs-r3")]));

        AssertJson(
            """
            {
              "assembly": "Fixtures",
              "schema": 1,
              "tests": [
                {
                  "case-sources": [],
                  "class": "Fixtures.Catalogued",
                  "kind": "fact",
                  "method": "Fixtures.Catalogued.Restores",
                  "monikers": ["tabs-r1", "tabs-r3"],
                  "renamed-from": null,
                  "unstable": []
                }
              ]
            }
            """,
            Catalog(tests));
    }

    [Fact]
    public void ATheoryNamesWhereItsCasesComeFromButNoRowsValues()
    {
        Type tests = Catalogued(("Rows", [
            Attribute<TheoryAttribute>(),
            Inline("first secret row"),
            Inline("second secret row"),
            new CustomAttributeBuilder(
                typeof(MemberDataAttribute).GetConstructor([typeof(string), typeof(object[])])!,
                ["Cases", Array.Empty<object>()],
                [typeof(MemberDataAttribute).GetProperty(nameof(MemberDataAttribute.MemberType))!],
                [typeof(TestCatalogTests)]),
            new CustomAttributeBuilder(typeof(ClassDataAttribute).GetConstructor([typeof(Type)])!, [typeof(TestCatalogTests)]),
        ]));

        JsonNode entry = Catalog(tests)["tests"]![0]!;

        Assert.Equal("theory", (string?)entry["kind"]);
        AssertJson(
            """
            [
              {"from": "Denice.Analyzers.Tests.TestCatalogTests", "source": "ClassData"},
              {"rows": 2, "source": "InlineData"},
              {"from": "Denice.Analyzers.Tests.TestCatalogTests.Cases", "source": "MemberData"}
            ]
            """,
            entry["case-sources"]);
        Assert.DoesNotContain("secret row", TestCatalog.Json("Fixtures", [tests]), StringComparison.Ordinal);
    }

    [Fact]
    public void ARenamedUnstableTestCarriesItsPreviousNameAndItsCauses()
    {
        ConstructorInfo unstable = typeof(UnstableAttribute).GetConstructor([typeof(string), typeof(string), typeof(string)])!;
        Type tests = Catalogued(("Renamed", [
            Attribute<FactAttribute>(),
            new CustomAttributeBuilder(typeof(RenamedFromAttribute).GetConstructor(OneString)!, ["Fixtures.Catalogued.Old"]),
            new CustomAttributeBuilder(unstable, ["slow host", "https://example.test/2", "timed out"]),
            new CustomAttributeBuilder(unstable, ["late audio", "https://example.test/1", "cycle late"]),
        ]));

        JsonNode entry = Catalog(tests)["tests"]![0]!;

        Assert.Equal("Fixtures.Catalogued.Old", (string?)entry["renamed-from"]);
        AssertJson(
            """
            [
              {"cause": "late audio", "issue": "https://example.test/1", "signature": "cycle late"},
              {"cause": "slow host", "issue": "https://example.test/2", "signature": "timed out"}
            ]
            """,
            entry["unstable"]);
    }

    [Fact]
    public void AMethodThatIsNotATestIsNotCatalogued()
    {
        Type tests = Catalogued(("Helper", [Checks("tabs-r3")]), ("Test", [Attribute<FactAttribute>()]));

        Assert.Equal("Fixtures.Catalogued.Test", (string?)Assert.Single(Catalog(tests)["tests"]!.AsArray())!["method"]);
    }

    [Fact]
    public void AnAssemblysCatalogListsItsTestsByTheNameTheirResultsCarry()
    {
        JsonNode catalog = JsonNode.Parse(TestCatalog.Json(typeof(TestCatalogTests).Assembly))!;

        Assert.Equal("Denice.Analyzers.Tests", (string?)catalog["assembly"]);
        Assert.Equal(TestCatalog.SchemaVersion, (int?)catalog["schema"]);
        string[] methods = [.. catalog["tests"]!.AsArray().Select(entry => (string)entry!["method"]!)];
        Assert.Contains(typeof(TestCatalogTests).FullName + "." + nameof(AnAssemblysCatalogListsItsTestsByTheNameTheirResultsCarry), methods);
        Assert.Contains(typeof(ChecksMonikerFormatAnalyzerTests).FullName + "." + nameof(ChecksMonikerFormatAnalyzerTests.AMonikerOfAnotherFormat_IsReported), methods);
        Assert.Equal(methods.Order(StringComparer.Ordinal), methods);
    }

    [Fact]
    public void XunitSeesEachMonikerAsAChecksTrait()
    {
        MethodInfo test = Catalogued(("Restores", [Checks("tabs-r1"), Checks("tabs-r3")])).GetMethod("Restores")!;

        string[] traits = [.. test.CustomAttributes
            .SelectMany(data => new ChecksTraitDiscoverer().GetTraits(new ReflectionAttributeInfo(data)))
            .Select(trait => trait.Key + "=" + trait.Value)
            .Order(StringComparer.Ordinal)];

        Assert.Equal(["Checks=tabs-r1", "Checks=tabs-r3"], traits);
    }

    // The JSON equals the expected JSON, whatever its spacing; the message shows what was written.
    private static void AssertJson(string expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), actual?.ToJsonString());

    private static JsonNode Catalog(Type tests) => JsonNode.Parse(TestCatalog.Json("Fixtures", [tests]))!;

    private static CustomAttributeBuilder Attribute<T>()
        where T : Attribute => new(typeof(T).GetConstructor(Type.EmptyTypes)!, []);

    private static CustomAttributeBuilder Checks(string moniker) => new(typeof(ChecksAttribute).GetConstructor(OneString)!, [moniker]);

    private static CustomAttributeBuilder Inline(string row) =>
        new(typeof(InlineDataAttribute).GetConstructor([typeof(object[])])!, [new object[] { row }]);

    /// <summary>Builds a public class Fixtures.Catalogued with one public method for each name, carrying its attributes.</summary>
    private static Type Catalogued(params (string Name, CustomAttributeBuilder[] Attributes)[] methods)
    {
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Fixtures"), AssemblyBuilderAccess.Run);
        TypeBuilder type = assembly.DefineDynamicModule("Fixtures").DefineType("Fixtures.Catalogued", TypeAttributes.Public | TypeAttributes.Sealed);
        foreach ((string name, CustomAttributeBuilder[] attributes) in methods)
        {
            MethodBuilder method = type.DefineMethod(name, MethodAttributes.Public, typeof(void), Type.EmptyTypes);
            method.GetILGenerator().Emit(OpCodes.Ret);
            foreach (CustomAttributeBuilder attribute in attributes)
            {
                method.SetCustomAttribute(attribute);
            }
        }

        return type.CreateType();
    }
}
