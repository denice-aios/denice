// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.TestHelpers;
using Xunit;

namespace Denice.Tests.Composition;

/// <summary>
/// <see cref="TestLayer.Register"/>: a test registers a whole assembly's services on its own layer by running that
/// assembly's <c>Register</c> method against it, so the code under test gets what that assembly registers, built new for
/// the test, and production's own instances are left alone.
/// </summary>
public sealed class TestLayerRegisterTests
{
    [Fact]
    public void Register_RunsAnAssemblysRegisterMethod_OnTheTestLayer()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Fail);

        TestLayer returned = t.Register(Denice.Engine.Registration.Register);

        Assert.Same(t, returned);
        IRunControl registered = ServiceLookup.Get<IRunControl>();
        Assert.IsType<RunControl>(registered);
        Assert.Same(registered, ServiceLookup.Get<IRunControl>());
        Assert.NotSame(ServiceLookup.Process.Production<IRunControl>(), registered);
    }

    [Fact]
    public void Register_WithNoMethod_Throws()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Fail);

        Assert.Throws<ArgumentNullException>(() => t.Register(null!));
    }
}
