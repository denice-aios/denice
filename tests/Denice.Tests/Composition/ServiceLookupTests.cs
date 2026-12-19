// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// The one locator and the pieces of its messages. The locator is reached only as <see cref="ServiceLookup.Instance"/>, and
/// the static forwards answer exactly what it answers.
/// </summary>
public sealed class ServiceLookupTests
{
    [Fact]
    public void TheOneLocator_AnswersTheSameThroughInstance_AndThroughTheStaticForwards()
    {
        ITestLayers lookup = Locator();
        var dep = new Dep("mine");
        Layer test = lookup.Begin(fallsThrough: false);
        test.Use<IDep>(dep);
        test.Add<IDep>(dep);

        Assert.Same(ServiceLookup.Instance, ServiceLookup.Instance);
        Assert.Same(dep, ServiceLookup.Get<IDep>());
        Assert.Same(dep, ServiceLookup.Instance.Resolve<IDep>());
        Assert.Same(ServiceLookup.All<IDep>(), ServiceLookup.Instance.ResolveAll<IDep>());
        Assert.Same(dep, Assert.Single(ServiceLookup.All<IDep>()));
        lookup.End(test);
    }

    [Theory]
    [InlineData(typeof(IDep), "IDep")]
    [InlineData(typeof(IReadOnlyList<string>), "IReadOnlyList<String>")]
    [InlineData(typeof(Dictionary<int, IList<string>>), "Dictionary<Int32, IList<String>>")]
    [InlineData(typeof(Dictionary<int, string>.KeyCollection), "KeyCollection<Int32, String>")]
    public void TypeNames_AreShort_AsWrittenInCode(Type type, string expected) =>
        Assert.Equal(expected, TypeName.Of(type));

    [Fact]
    public void TheException_NamesEachProblemOnItsOwnLine()
    {
        var empty = new ServiceRegistrationException();
        var one = new ServiceRegistrationException("IDep: not registered");
        var cause = new InvalidOperationException("boom");
        var caused = new ServiceRegistrationException("IDep: its factory threw", cause);

        Assert.Empty(empty.Problems);
        Assert.Equal("Services could not be built:", empty.Message);
        Assert.Equal(["IDep: not registered"], one.Problems);
        Assert.Equal("Services could not be built:\n  - IDep: not registered", one.Message);
        Assert.Null(one.InnerException);
        Assert.Same(cause, caused.InnerException);
    }
}
