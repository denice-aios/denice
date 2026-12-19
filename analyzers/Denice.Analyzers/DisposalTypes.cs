// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The types and members DN0109 recognizes in one compilation, with CA2000's decisions about them: which types are
/// disposable, which disposable types never need disposing (Task, StringReader, MemoryStream), which methods dispose,
/// which parameter types are taken to own what they are given (Stream, TextReader, TextWriter, IResourceReader), which
/// methods add to a collection, and the <c>[Owned]</c> and <c>[Borrowed]</c> marks; and the native things
/// (<see cref="NativeThings"/>) it tracks beside them.
/// </summary>
internal sealed class DisposalTypes
{
    private const string DisposeName = "Dispose";

    private static readonly ImmutableHashSet<string> CollectionAddNames =
        ImmutableHashSet.Create(StringComparer.Ordinal, "Add", "AddOrUpdate", "GetOrAdd", "TryAdd", "TryUpdate");

    private readonly Compilation _compilation;
    private readonly NativeOwnerTable _owners;
    private readonly INamedTypeSymbol _disposable;
    private readonly INamedTypeSymbol? _asyncDisposable;
    private readonly INamedTypeSymbol? _configuredAsyncDisposable;
    private readonly INamedTypeSymbol? _valueTask;
    private readonly INamedTypeSymbol? _configuredValueTaskAwaitable;
    private readonly INamedTypeSymbol? _stringReader;
    private readonly INamedTypeSymbol? _memoryStream;
    private readonly INamedTypeSymbol? _owned;
    private readonly INamedTypeSymbol? _borrowed;
    private readonly ImmutableHashSet<INamedTypeSymbol> _transferTypes;
    private readonly ImmutableHashSet<INamedTypeSymbol> _collectionTypes;

    private DisposalTypes(Compilation compilation, INamedTypeSymbol disposable, NativeOwnerTable owners)
    {
        _compilation = compilation;
        _owners = owners;
        _disposable = disposable;
        _asyncDisposable = compilation.GetTypeByMetadataName("System.IAsyncDisposable");
        _configuredAsyncDisposable = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ConfiguredAsyncDisposable");
        Task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
        GenericTask = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
        _valueTask = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask");
        _configuredValueTaskAwaitable = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable");
        TaskAsyncEnumerableExtensions = compilation.GetTypeByMetadataName("System.Threading.Tasks.TaskAsyncEnumerableExtensions");
        _stringReader = compilation.GetTypeByMetadataName("System.IO.StringReader");
        _memoryStream = compilation.GetTypeByMetadataName("System.IO.MemoryStream");
        Exception = compilation.GetTypeByMetadataName("System.Exception");
        Activator = compilation.GetTypeByMetadataName("System.Activator");
        Interlocked = compilation.GetTypeByMetadataName("System.Threading.Interlocked");
        _owned = compilation.GetTypeByMetadataName(NativeThings.OwnedAttributeName);
        _borrowed = compilation.GetTypeByMetadataName("Denice.Abstractions.Ownership.BorrowedAttribute");
        _transferTypes = Resolve(compilation, "System.IO.Stream", "System.IO.TextReader", "System.IO.TextWriter", "System.Resources.IResourceReader");
        _collectionTypes = Resolve(compilation, "System.Collections.ICollection", "System.Collections.Generic.ICollection`1", "System.Collections.Generic.IReadOnlyCollection`1");
        Natives = NativeThings.Of(compilation);
    }

    /// <summary>Gets the compilation's native things: the native values the analysis tracks as it tracks disposable
    /// objects, and which calls create and release them.</summary>
    public NativeThings Natives { get; }

    /// <summary>Gets <c>System.Threading.Tasks.Task</c>.</summary>
    public INamedTypeSymbol? Task { get; }

    /// <summary>Gets <c>System.Threading.Tasks.Task&lt;TResult&gt;</c>.</summary>
    public INamedTypeSymbol? GenericTask { get; }

    /// <summary>Gets <c>System.Threading.Tasks.TaskAsyncEnumerableExtensions</c>.</summary>
    public INamedTypeSymbol? TaskAsyncEnumerableExtensions { get; }

    /// <summary>Gets <c>System.Exception</c>.</summary>
    public INamedTypeSymbol? Exception { get; }

    /// <summary>Gets <c>System.Activator</c>.</summary>
    public INamedTypeSymbol? Activator { get; }

    /// <summary>Gets <c>System.Threading.Interlocked</c>.</summary>
    public INamedTypeSymbol? Interlocked { get; }

    /// <summary>Gets the asynchronous disposable interface, if the compilation has it.</summary>
    public INamedTypeSymbol? AsyncDisposable => _asyncDisposable;

    /// <summary>Resolves the types of a compilation, or returns null when it has no <see cref="IDisposable"/>, as CA2000
    /// then does not run.</summary>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The types, or null.</returns>
    public static DisposalTypes? Of(Compilation compilation) => Of(compilation, NativeOwners.Table);

    /// <summary>Resolves the types of a compilation against a native owner table, or returns null when it has no
    /// <see cref="IDisposable"/>.</summary>
    /// <param name="compilation">The compilation.</param>
    /// <param name="owners">The native owner table, for which fields keep a native value for the process.</param>
    /// <returns>The types, or null.</returns>
    public static DisposalTypes? Of(Compilation compilation, NativeOwnerTable owners)
    {
        INamedTypeSymbol? disposable = compilation.GetTypeByMetadataName("System.IDisposable");
        return disposable is null ? null : new DisposalTypes(compilation, disposable, owners);
    }

    /// <summary>Returns whether a field keeps a native value for the whole process (<see cref="NativeOwnerTable.KeepsForProcess"/>).</summary>
    /// <param name="field">The field.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool KeepsForProcess(IFieldSymbol field) => _owners.KeepsForProcess(_compilation, field);

    /// <summary>Returns whether a value of the type is disposable.</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsDisposable(ITypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        if (type.IsReferenceType)
        {
            return IsOrImplements(type, _disposable) || (_asyncDisposable is not null && IsOrImplements(type, _asyncDisposable));
        }

        if (SymbolEqualityComparer.Default.Equals(type, _configuredAsyncDisposable))
        {
            return true;
        }

        return type.IsRefLikeType && type.GetMembers(DisposeName).OfType<IMethodSymbol>().Any(HasDisposeSignatureByConvention);
    }

    /// <summary>Returns whether a disposable type never needs disposing: a task, a <c>StringReader</c> or a
    /// <c>MemoryStream</c> (not a type derived from it).</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it never needs disposing.</returns>
    public bool NeedsNoDispose(ITypeSymbol type) =>
        TypeFacts.DerivesFrom(type, Task, baseTypesOnly: true)
        || SymbolEqualityComparer.Default.Equals(type, _stringReader)
        || SymbolEqualityComparer.Default.Equals(type, _memoryStream);

    /// <summary>Returns whether a parameter of the type is taken to own what it is given.</summary>
    /// <param name="type">The parameter's type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsTransferType(ITypeSymbol type) => type is INamedTypeSymbol named && _transferTypes.Contains(named);

    /// <summary>Returns the mark on a parameter (or, for the borrow rule, on a field or property): <c>[Owned]</c>,
    /// <c>[Borrowed]</c>, or none.</summary>
    /// <param name="symbol">The parameter, field or property.</param>
    /// <returns>The mark.</returns>
    public OwnershipMark MarkOf(ISymbol symbol)
    {
        foreach (INamedTypeSymbol? attribute in symbol.GetAttributes().Select(attribute => attribute.AttributeClass))
        {
            if (_owned is not null && SymbolEqualityComparer.Default.Equals(attribute, _owned))
            {
                return OwnershipMark.Owned;
            }

            if (_borrowed is not null && SymbolEqualityComparer.Default.Equals(attribute, _borrowed))
            {
                return OwnershipMark.Borrowed;
            }
        }

        return OwnershipMark.None;
    }

    /// <summary>Returns whether a method is taken to add its arguments to a collection.</summary>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsCollectionAdd(IMethodSymbol method) =>
        !_collectionTypes.IsEmpty
        && (CollectionAddNames.Contains(method.Name) || method.Name.StartsWith("Add", StringComparison.Ordinal))
        && method.ContainingType.AllInterfaces.Any(implemented => _collectionTypes.Contains(implemented.OriginalDefinition));

    /// <summary>Returns how a method disposes the instance it is called on, if it does.</summary>
    /// <param name="method">The method.</param>
    /// <returns>The kind.</returns>
    public DisposeMethodKind DisposeMethodKindOf(IMethodSymbol method)
    {
        if (!IsDisposable(method.ContainingType))
        {
            return DisposeMethodKind.None;
        }

        if (IsDisposeImplementation(method)
            || (SymbolEqualityComparer.Default.Equals(method.ContainingType, _disposable) && HasDisposeSignature(method))
            || (method.ContainingType.IsRefLikeType && HasDisposeSignatureByConvention(method)))
        {
            return DisposeMethodKind.Dispose;
        }

        return OtherDisposeMethodKind(method);
    }

    /// <summary>
    /// Returns whether a method's body creates a disposable object (a creation, an invocation or an <c>out</c> argument
    /// of a disposable type) or is a constructor with a <c>Stream</c>, <c>TextReader</c>, <c>TextWriter</c> or
    /// <c>IResourceReader</c> parameter: CA2000 and CA2213 analyze only such methods (HasAnyDisposableCreationDescendant).
    /// </summary>
    /// <param name="blocks">The method's operation blocks.</param>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool HasDisposableCreation(ImmutableArray<IOperation> blocks, IMethodSymbol method) =>
        blocks.SelectMany(block => block.DescendantsAndSelf()).Any(IsDisposableCreation)
        || (method.MethodKind == MethodKind.Constructor && method.Parameters.Any(parameter => IsTransferType(parameter.Type)));

    /// <summary>Returns whether an operation creates a disposable object, as CA2000 and CA2213 count creations.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool IsDisposableCreation(IOperation operation) =>
        (operation.Kind is OperationKind.ObjectCreation or OperationKind.TypeParameterObjectCreation or OperationKind.DynamicObjectCreation or OperationKind.Invocation
            || operation.Parent is IArgumentOperation { Parameter.RefKind: RefKind.Out })
        && IsDisposable(operation.Type);

    /// <summary>
    /// Returns whether a method's body makes a native value (<see cref="NativeThings.IsNativeValue"/>): a call whose
    /// result, or an <c>out</c> argument, is one. Such a method is analyzed as one that creates a disposable object is.
    /// </summary>
    /// <param name="blocks">The method's operation blocks.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool HasNativeCreation(ImmutableArray<IOperation> blocks) =>
        blocks.SelectMany(block => block.DescendantsAndSelf()).Any(operation =>
            (operation.Kind is OperationKind.Invocation or OperationKind.FunctionPointerInvocation
                || operation.Parent is IArgumentOperation { Parameter.RefKind: RefKind.Out or RefKind.Ref })
            && Natives.IsNativeValue(operation.Type));

    /// <summary>Returns whether a method takes or returns a value that may be disposable, or a native value, so
    /// interprocedural analysis of a call to it can matter on non-exception paths.</summary>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> when it may.</returns>
    public bool HandlesPossibleDisposable(IMethodSymbol method) =>
        CanBeDisposable(method.ReturnType) || method.Parameters.Any(parameter => CanBeDisposable(parameter.Type));

    /// <summary>Returns whether the analysis tracks whether an object of the type is disposed (or, for a native value,
    /// released): a disposable type, or a native value (<see cref="NativeThings.IsNativeValue"/>).</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool IsOwnable(ITypeSymbol? type) => IsDisposable(type) || Natives.IsNativeValue(type);

    /// <summary>Returns whether a value of the type is a native value that is not disposable: it is released by a call
    /// that closes, frees or releases it, not by <c>Dispose</c>.</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsReleasedNative(ITypeSymbol? type) => !IsDisposable(type) && Natives.IsNativeValue(type);

    private static ImmutableHashSet<INamedTypeSymbol> Resolve(Compilation compilation, params string[] names) =>
        names.Select(compilation.GetTypeByMetadataName).OfType<INamedTypeSymbol>().ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    private static bool IsOrImplements(ITypeSymbol type, INamedTypeSymbol @interface) =>
        SymbolEqualityComparer.Default.Equals(type, @interface)
        || type.AllInterfaces.Any(implemented => SymbolEqualityComparer.Default.Equals(implemented, @interface));

    private static bool HasDisposeSignature(IMethodSymbol method) =>
        string.Equals(method.Name, DisposeName, StringComparison.Ordinal) && method.MethodKind == MethodKind.Ordinary && method.ReturnsVoid && method.Parameters.IsEmpty;

    private static bool HasDisposeSignatureByConvention(IMethodSymbol method) =>
        HasDisposeSignature(method) && !method.IsStatic && method.DeclaredAccessibility != Accessibility.Private;

    private static bool HasDisposeBoolSignature(IMethodSymbol method) =>
        string.Equals(method.Name, DisposeName, StringComparison.Ordinal) && method.MethodKind == MethodKind.Ordinary && method.ReturnsVoid && method.Parameters.Length == 1
        && method.Parameters[0].Type.SpecialType == SpecialType.System_Boolean && method.Parameters[0].RefKind == RefKind.None;

    private static bool HasCloseSignature(IMethodSymbol method) =>
        string.Equals(method.Name, "Close", StringComparison.Ordinal) && method.MethodKind == MethodKind.Ordinary && method.ReturnsVoid && method.Parameters.IsEmpty;

    private static bool IsImplementationOf(IMethodSymbol method, INamedTypeSymbol? @interface, string name) =>
        @interface?.GetMembers(name).FirstOrDefault() is IMethodSymbol member
        && SymbolEqualityComparer.Default.Equals(method, method.ContainingType.FindImplementationForInterfaceMember(member));

    private bool CanBeDisposable(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_Object || TypeFacts.DerivesFrom(type, _disposable) || type.TypeKind == TypeKind.Delegate
        || Natives.IsNativeValue(type);

    private bool IsDisposeImplementation(IMethodSymbol method)
    {
        if (method.IsOverride)
        {
            return method.OverriddenMethod is { } overridden && IsDisposeImplementation(overridden);
        }

        return method.ReturnsVoid && method.Parameters.IsEmpty && IsImplementationOf(method, _disposable, DisposeName);
    }

    private bool IsAsyncDisposeImplementation(IMethodSymbol method)
    {
        if (method.IsOverride)
        {
            return method.OverriddenMethod is { } overridden && IsAsyncDisposeImplementation(overridden);
        }

        return SymbolEqualityComparer.Default.Equals(method.ReturnType, _valueTask) && method.Parameters.IsEmpty
            && IsImplementationOf(method, _asyncDisposable, "DisposeAsync");
    }

    private bool HasDisposeAsyncSignature(IMethodSymbol method) =>
        string.Equals(method.Name, "DisposeAsync", StringComparison.Ordinal) && method.MethodKind == MethodKind.Ordinary && method.Parameters.IsEmpty
        && (SymbolEqualityComparer.Default.Equals(method.ReturnType, Task)
            || SymbolEqualityComparer.Default.Equals(method.ReturnType, _valueTask)
            || SymbolEqualityComparer.Default.Equals(method.ReturnType, _configuredValueTaskAwaitable));

    private bool HasDisposeCoreAsyncSignature(IMethodSymbol method)
    {
        if (method.Name is not ("DisposeAsyncCore" or "DisposeCoreAsync") || method.MethodKind != MethodKind.Ordinary)
        {
            return false;
        }

        bool overridesWithBool = method.IsOverride && SymbolEqualityComparer.Default.Equals(method.ReturnType, Task)
            && method.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_Boolean;
        bool virtualValueTask = (method.IsVirtual || method.IsOverride) && SymbolEqualityComparer.Default.Equals(method.ReturnType, _valueTask)
            && method.Parameters.IsEmpty;
        return overridesWithBool || virtualValueTask;
    }

    private DisposeMethodKind OtherDisposeMethodKind(IMethodSymbol method)
    {
        if (HasDisposeBoolSignature(method))
        {
            return DisposeMethodKind.DisposeBool;
        }

        if (IsAsyncDisposeImplementation(method) || HasDisposeAsyncSignature(method))
        {
            return DisposeMethodKind.DisposeAsync;
        }

        if (HasDisposeCoreAsyncSignature(method))
        {
            return DisposeMethodKind.DisposeCoreAsync;
        }

        if (HasCloseSignature(method))
        {
            return DisposeMethodKind.Close;
        }

        bool closeAsync = Task is not null && method.Parameters.IsEmpty && string.Equals(method.Name, "CloseAsync", StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(method.ReturnType, Task);
        return closeAsync ? DisposeMethodKind.CloseAsync : DisposeMethodKind.None;
    }
}
