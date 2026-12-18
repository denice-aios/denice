// Copyright (c) Denice.ai. All rights reserved.

using System.Reflection;
using System.Reflection.Emit;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;
using Xunit.Sdk;

namespace Denice.Tests;

/// <summary>
/// The Unstable flag (<see cref="UnstableAttribute"/>): the listing eng/rerun-unstable-tests.py reads has one line per cause
/// of each flagged test, and xUnit sees the flagged test's traits. The flagged tests are built at run time, so this test
/// assembly's own listing stays the real one.
/// </summary>
public sealed class UnstableTestsTests
{
    [Fact]
    public void ATestWithTwoCausesIsListedOnceForEachCauseWithItsIssueAndSignature()
    {
        Type flagged = Flagged(("first cause", "https://example.test/1", "first signature"), ("second cause", "https://example.test/2", "second signature"));

        UnstableTests.Lines([flagged]).Should().Equal(
            "Fixtures.Flagged.Test\tfirst cause\thttps://example.test/1\tfirst signature",
            "Fixtures.Flagged.Test\tsecond cause\thttps://example.test/2\tsecond signature");
    }

    [Fact]
    public void ATestWithoutTheFlagIsNotListed() => UnstableTests.Lines([Flagged()]).Should().BeEmpty();

    [Theory]
    [InlineData("")]
    [InlineData("a\ttab")]
    [InlineData("a\nline break")]
    public void ASignatureThatCannotBeOneFieldOfOneLineIsRefused(string signature)
    {
        Type flagged = Flagged(("cause", "https://example.test/1", signature));

        Action listing = () => _ = UnstableTests.Lines([flagged]);

        listing.Should().Throw<InvalidOperationException>().WithMessage("*Fixtures.Flagged.Test*");
    }

    [Fact]
    public void XunitSeesAFlaggedTestAsUnstableWithEachOfItsCauses()
    {
        MethodInfo test = Flagged(("first cause", "https://example.test/1", "s1"), ("second cause", "https://example.test/2", "s2")).GetMethod("Test")!;

        var traits = test.CustomAttributes
            .Select(data => new UnstableTraitDiscoverer().GetTraits(new ReflectionAttributeInfo(data)))
            .SelectMany(pairs => pairs)
            .ToList();

        traits.Should().Equal(
            new KeyValuePair<string, string>("Stability", "Unstable"),
            new KeyValuePair<string, string>("UnstableCause", "first cause https://example.test/1"),
            new KeyValuePair<string, string>("Stability", "Unstable"),
            new KeyValuePair<string, string>("UnstableCause", "second cause https://example.test/2"));
    }

    /// <summary>Builds a class Fixtures.Flagged whose method Test carries one Unstable flag for each cause given.</summary>
    private static Type Flagged(params (string Cause, string Issue, string Signature)[] causes)
    {
        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Flagged"), AssemblyBuilderAccess.Run);
        TypeBuilder type = assembly.DefineDynamicModule("Flagged").DefineType("Fixtures.Flagged", TypeAttributes.Public | TypeAttributes.Sealed);
        MethodBuilder method = type.DefineMethod("Test", MethodAttributes.Public, typeof(void), Type.EmptyTypes);
        method.GetILGenerator().Emit(OpCodes.Ret);
        ConstructorInfo flag = typeof(UnstableAttribute).GetConstructor([typeof(string), typeof(string), typeof(string)])!;
        foreach ((string cause, string issue, string signature) in causes)
        {
            method.SetCustomAttribute(new CustomAttributeBuilder(flag, [cause, issue, signature]));
        }

        return type.CreateType();
    }
}
