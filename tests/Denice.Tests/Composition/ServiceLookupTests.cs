// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// The lookup's life and the pieces of its messages. Only Program may start the process lookup (DN0017), and this test
/// process runs tests on it through TestLookup, so the life of a lookup is walked on its own instance: get before
/// start, start, get, start again.
/// </summary>
public sealed class ServiceLookupTests
{
    [Fact]
    public void ALookup_RefusesGetBeforeStart_StartsOnce_AndThenAnswers()
    {
        var lookup = ServiceLookup.NewForTests();
        Assert.Throws<InvalidOperationException>(() => lookup.Resolve<IDep>());

        IServiceLookup resolver = lookup.Start(r => r.Shared<IDep>(_ => new Dep("process")));

        Assert.Same(resolver.Resolve<IDep>(), lookup.Resolve<IDep>());
        Assert.Equal("process", lookup.Resolve<IDep>().Name);
        Assert.Throws<InvalidOperationException>(() => lookup.Start(_ => { }));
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
