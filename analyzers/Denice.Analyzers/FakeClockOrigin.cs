// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Decides whether an <c>ISystemServices</c> value is PROVABLY carrying a fake clock (DN0042), by tracing it back to the
/// test <c>SystemServicesBuilder</c> chain that built it. Proven fake means the chain substitutes the clock with
/// <c>With(TimeProvider)</c> — the only way a test hands the container a clock — or starts from <c>Fake()</c>, whose
/// default clock is a <c>FakeTimeProvider</c>. A chain that starts from <c>Real()</c> without <c>With(TimeProvider)</c>
/// carries the real clock. Tracing follows the value through locals (every value written to the local in the enclosing
/// member, and, for a builder local, a <c>With(TimeProvider)</c> called on it there); anything else — a parameter, a
/// field, a property, a call to some other method — is untraceable, and an untraceable origin is NOT proven fake, so a
/// real clock cannot be laundered through a helper's parameter or a field.
/// </summary>
internal static class FakeClockOrigin
{
    private const string BuildMethodName = "Build";
    private const string WithMethodName = "With";
    private const string FakeMethodName = "Fake";

    /// <summary>
    /// Gets a value indicating whether <paramref name="services"/> — the receiver of a <c>Clock</c> read — provably
    /// carries a fake clock.
    /// </summary>
    /// <param name="services">The operation producing the <c>ISystemServices</c> value.</param>
    /// <returns><see langword="true"/> only when every traced origin is a fake-clocked builder chain.</returns>
    internal static bool IsProvablyFake(IOperation? services)
    {
        return Traces(services, IsFakeBuild);
    }

    // A Build() call on the test builder is fake exactly when its builder chain is.
    private static bool IsFakeBuild(IOperation operation)
    {
        return operation is IInvocationOperation invocation
            && IsBuilderMember(invocation.TargetMethod, BuildMethodName)
            && IsFakeChain(invocation.Instance);
    }

    private static bool IsFakeChain(IOperation? builder)
    {
        IOperation? value = Unwrap(builder);
        if (value is ILocalReferenceOperation local)
        {
            // The builder is mutable: With(TimeProvider) called on the local anywhere in the member substitutes the clock.
            return SubstitutesClockOn(local) || Traces(local, IsFakeChainLink);
        }

        return IsFakeChainLink(value);
    }

    private static bool IsFakeChainLink(IOperation? operation)
    {
        if (Unwrap(operation) is not IInvocationOperation invocation
            || !CompositionPoint.IsBuilderInTestHelpers(invocation.TargetMethod.ContainingType))
        {
            return false;
        }

        IMethodSymbol method = invocation.TargetMethod;
        if (IsClockSubstitution(method) || (method.IsStatic && string.Equals(method.Name, FakeMethodName, StringComparison.Ordinal)))
        {
            return true;
        }

        // Any other chained builder call (With(other service), Wrap, SimulateFileSystem) keeps the chain's clock; a
        // static start that is not Fake() — Real() — is the real clock.
        return !method.IsStatic && IsFakeChain(invocation.Instance);
    }

    private static bool IsClockSubstitution(IMethodSymbol method)
    {
        return string.Equals(method.Name, WithMethodName, StringComparison.Ordinal)
            && method.Parameters.Length == 1
            && WellKnownType.Is(method.Parameters[0].Type as INamedTypeSymbol, KnownNamespaces.System, BoundaryServices.TimeProviderName);
    }

    private static bool SubstitutesClockOn(ILocalReferenceOperation local)
    {
        return Root(local).Descendants().OfType<IInvocationOperation>().Any(invocation =>
            IsClockSubstitution(invocation.TargetMethod)
            && CompositionPoint.IsBuilderInTestHelpers(invocation.TargetMethod.ContainingType)
            && ReachesLocal(invocation.Instance, local.Local));
    }

    private static bool ReachesLocal(IOperation? operation, ILocalSymbol local)
    {
        IOperation? value = Unwrap(operation);
        return value switch
        {
            ILocalReferenceOperation reference => SymbolEqualityComparer.Default.Equals(reference.Local, local),
            IInvocationOperation { TargetMethod.IsStatic: false } invocation => ReachesLocal(invocation.Instance, local),
            _ => false,
        };
    }

    // Holds when the value is (through locals) only ever produced by origins that satisfy isFake, and at least one.
    private static bool Traces(IOperation? operation, Func<IOperation, bool> isFake)
    {
        IOperation? value = Unwrap(operation);
        if (value is null)
        {
            return false;
        }

        if (value is not ILocalReferenceOperation local)
        {
            return isFake(value);
        }

        IOperation[] writes = WritesTo(local).ToArray();
        return writes.Length > 0 && writes.All(write => Unwrap(write) is not ILocalReferenceOperation && isFake(Unwrap(write)!));
    }

    private static IEnumerable<IOperation> WritesTo(ILocalReferenceOperation local)
    {
        foreach (IOperation operation in Root(local).Descendants())
        {
            switch (operation)
            {
                case IVariableDeclaratorOperation declarator
                    when SymbolEqualityComparer.Default.Equals(declarator.Symbol, local.Local) && declarator.GetVariableInitializer() is { } initializer:
                    yield return initializer.Value;
                    break;
                case ISimpleAssignmentOperation assignment
                    when assignment.Target is ILocalReferenceOperation target && SymbolEqualityComparer.Default.Equals(target.Local, local.Local):
                    yield return assignment.Value;
                    break;
                case IArgumentOperation { Parameter.RefKind: not RefKind.None, Value: ILocalReferenceOperation passed }
                    when SymbolEqualityComparer.Default.Equals(passed.Local, local.Local):
                    // Written by a ref/out call: untraceable, so it can never be proven fake.
                    yield return passed;
                    break;
            }
        }
    }

    private static IOperation Root(IOperation operation)
    {
        IOperation current = operation;
        while (current.Parent is not null)
        {
            current = current.Parent;
        }

        return current;
    }

    private static IOperation? Unwrap(IOperation? operation)
    {
        IOperation? current = operation;
        while (current is IConversionOperation or IParenthesizedOperation)
        {
            current = current is IConversionOperation conversion ? conversion.Operand : ((IParenthesizedOperation)current).Operand;
        }

        return current;
    }

    private static bool IsBuilderMember(IMethodSymbol method, string name)
    {
        return string.Equals(method.Name, name, StringComparison.Ordinal) && CompositionPoint.IsBuilderInTestHelpers(method.ContainingType);
    }
}
