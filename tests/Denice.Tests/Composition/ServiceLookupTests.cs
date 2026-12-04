// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Composition;
using Xunit;
using static Denice.Tests.Composition.Parts;

namespace Denice.Tests.Composition;

/// <summary>
/// The process-wide <see cref="ServiceLookup"/> and the pieces of its messages. The process has one lookup and it
/// starts once, so a single test walks it through its whole life: get before start, start, get, start again. Nothing
/// else in this test process starts it.
/// </summary>
public sealed class ServiceLookupTests
{
    [Fact]
    public void TheProcessLookup_RefusesGetBeforeStart_StartsOnce_AndThenAnswers()
    {
        Assert.Throws<InvalidOperationException>(() => ServiceLookup.Get<IDep>());

        Resolver resolver = ServiceLookup.Start(r => r.Shared<IDep>(_ => new Dep("process")));

        Assert.Same(resolver.Get<IDep>(), ServiceLookup.Get<IDep>());
        Assert.Equal("process", ServiceLookup.Get<IDep>().Name);
        Assert.Throws<InvalidOperationException>(() => ServiceLookup.Start(_ => { }));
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
