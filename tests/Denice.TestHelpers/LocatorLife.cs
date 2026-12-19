// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// The locator's life before anything starts it, each case run in a fixture child process of its own, because the one
/// locator of a test process is started for tests before any test runs. The child's entry point hands its arguments to
/// <see cref="Ran"/> before it starts the test lookup, so the case meets a locator nothing has started. A case that does
/// not hold throws, and the child exits non-zero with the reason on its standard error.
/// </summary>
public static class LocatorLife
{
    /// <summary>Getting a service before the locator starts says to call <c>ServiceLookup.Start</c>.</summary>
    public const string GetBeforeStart = "locator-get-before-start";

    /// <summary>A test layer that falls through cannot begin before production starts.</summary>
    public const string FallsThroughNeedsProduction = "locator-falls-through-needs-production";

    /// <summary>A test layer for the whole process that falls through cannot begin before production starts.</summary>
    public const string WholeProcessFallsThroughNeedsProduction = "locator-whole-process-falls-through-needs-production";

    /// <summary>Production's answer cannot be read before production starts.</summary>
    public const string ProductionBeforeStart = "locator-production-before-start";

    /// <summary>A test layer that fails what it does not fake needs no production.</summary>
    public const string FailsWhatItDidNotFakeNeedsNoProduction = "locator-fails-what-it-did-not-fake-needs-no-production";

    private const string NotStarted = "ServiceLookup.Start has not completed";

    private const string ProductionNotStarted = "Production has not started";

    /// <summary>The service a case fakes.</summary>
    private interface IFaked
    {
    }

    /// <summary>A service a case does not fake.</summary>
    private interface INotFaked
    {
    }

    /// <summary>
    /// Runs the case <paramref name="args"/> name, as a fixture child's arguments (the case and its output folder), on the
    /// locator nothing has started yet.
    /// </summary>
    /// <param name="args">The child's arguments.</param>
    /// <returns>Whether the arguments named a case, which then held.</returns>
    /// <exception cref="InvalidOperationException">The case did not hold.</exception>
    public static bool Ran(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Action? check = args is [string scenario, _] ? Case(scenario) : null;
        check?.Invoke();
        return check is not null;
    }

    private static Action? Case(string scenario) => scenario switch
    {
        GetBeforeStart => () =>
        {
            Refused<InvalidOperationException>(GetBeforeStart, NotStarted, () => ServiceLookup.Get<IFaked>());
            Refused<InvalidOperationException>(GetBeforeStart, NotStarted, () => ServiceLookup.All<IFaked>());
            Refused<InvalidOperationException>(GetBeforeStart, NotStarted, () => ServiceLookup.Instance.Resolve<IFaked>());
        },
        FallsThroughNeedsProduction => () => Refused<InvalidOperationException>(
            FallsThroughNeedsProduction, "Production has not started for tests", () => ServiceLookup.Process.Begin(fallsThrough: true)),
        WholeProcessFallsThroughNeedsProduction => () => Refused<InvalidOperationException>(
            WholeProcessFallsThroughNeedsProduction, "Production has not started for tests", () => ServiceLookup.Process.BeginForProcess(fallsThrough: true)),
        ProductionBeforeStart => () => Refused<InvalidOperationException>(
            ProductionBeforeStart, ProductionNotStarted, () => ServiceLookup.Process.Production<IFaked>()),
        FailsWhatItDidNotFakeNeedsNoProduction => AnswersOnlyWhatItFaked,
        _ => null,
    };

    // A test layer that fails what it does not fake begins with nothing below it, answers what it faked, and names what
    // it did not.
    private static void AnswersOnlyWhatItFaked()
    {
        var faked = new Faked();
        Layer layer = ServiceLookup.Process.Begin(fallsThrough: false);
        layer.Use<IFaked>(faked);
        if (!ReferenceEquals(faked, ServiceLookup.Get<IFaked>()))
        {
            throw new InvalidOperationException(FailsWhatItDidNotFakeNeedsNoProduction + ": the layer did not answer what it faked.");
        }

        Refused<ServiceRegistrationException>(FailsWhatItDidNotFakeNeedsNoProduction, "Services could not be built", () => ServiceLookup.Get<INotFaked>());
        ServiceLookup.Process.End(layer);
    }

    // Holds when the call throws TException with a message that starts with the expected text.
    private static void Refused<TException>(string scenario, string message, Func<object> call)
        where TException : Exception
    {
        try
        {
            _ = call();
        }
        catch (TException refused) when (refused.Message.StartsWith(message, StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException($"{scenario}: expected {typeof(TException).Name} starting \"{message}\", but the call was not refused that way.");
    }

    private sealed class Faked : IFaked
    {
    }
}
