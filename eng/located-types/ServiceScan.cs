// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.LocatedTypes;

/// <summary>
/// Reads one production assembly, compiled for one OS, into <see cref="ServiceTraces"/>: every class and struct declared
/// in its source (generated files left out) with its fields, every call it makes on I/O, native code or the lookup, every
/// <c>new</c> of a Denice type outside a <c>Register</c> method, and every registration with the classes it reaches. A call
/// is charged to the nearest enclosing type declaration, so a nested type is a type of its own.
/// </summary>
internal static partial class ServiceScan
{
    private const string ObjFolder = "obj";

    private static readonly char[] PathSeparators = ['/', '\\'];

    private static readonly string[] FileTypes =
        ["File", "Directory", "FileInfo", "DirectoryInfo", "FileStream", "StreamReader", "StreamWriter", "FileSystemWatcher", "RandomAccess", "DriveInfo", "FileSystemInfo"];

    /// <summary>
    /// Reads every class and struct of <paramref name="compilation"/>, and every call and <c>new</c> in its source.
    /// </summary>
    /// <param name="compilation">The assembly's compilation, free of errors.</param>
    /// <param name="native">What the scan asks about native: the compilation's one definition of native, and the package
    /// each referenced package assembly came from (by assembly name), whose types held in fields are listed.</param>
    /// <param name="into">Where the traces go.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    internal static void Read(Compilation compilation, (NativeDefinition Definition, IReadOnlyDictionary<string, string> Packages) native, ServiceTraces into, CancellationToken cancellationToken)
    {
        foreach (INamedTypeSymbol type in TypesIn(compilation.Assembly.GlobalNamespace))
        {
            ReadType(type, compilation, native, into, cancellationToken);
        }

        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => !IsGenerated(tree.FilePath)))
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (SyntaxNode node in tree.GetRoot(cancellationToken).DescendantNodes())
            {
                ReadNode(node, model, into, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Reads one registration: each class it reaches, with how the factory gives it; a registration that reaches no class
    /// (a factory of another shape) is kept too, for the type it locates.
    /// </summary>
    /// <param name="registration">The registration.</param>
    /// <param name="site">The registration's file and line.</param>
    /// <param name="model">The semantic model of the registration's syntax tree.</param>
    /// <param name="into">Where the traces go.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    internal static void Read(LocatedRegistration registration, string site, SemanticModel model, ServiceTraces into, CancellationToken cancellationToken)
    {
        string located = FieldKinds.NameOf(registration.Located);
        (string Shape, ITypeSymbol Reached)[] reached = Reached(registration, model, cancellationToken).ToArray();
        foreach ((string shape, ITypeSymbol type) in reached)
        {
            into.Registrations.Add(new RegistrationTrace(registration.Form, shape, located, FieldKinds.NameOf(type), site));
        }

        if (reached.Length == 0)
        {
            into.Registrations.Add(new RegistrationTrace(registration.Form, RegistrationTrace.Other, located, RegistrationTrace.NoClass, site));
        }
    }

    /// <summary>
    /// Gets the file and line of <paramref name="location"/>, relative to the repository root the pass runs in.
    /// </summary>
    /// <param name="location">The location.</param>
    /// <returns>The site, <c>path:line</c>.</returns>
    internal static string SiteOf(Location location)
    {
        FileLinePositionSpan span = location.GetLineSpan();
        return $"{FactFile.RelativePath(span.Path)}:{span.StartLinePosition.Line + 1}";
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="path"/> is a file the build generated (under an obj folder), not
    /// source anyone wrote.
    /// </summary>
    /// <param name="path">The file's path.</param>
    /// <returns><see langword="true"/> for a generated file.</returns>
    internal static bool IsGenerated(string? path) =>
        path is not null && path.Split(PathSeparators).Contains(ObjFolder, StringComparer.Ordinal);

    // The classes a registration reaches, with how: the class its factory makes with new; the service an alias gets; the
    // classes a maker lambda or a choice makes with new; the type whose member a method group names.
    private static IEnumerable<(string Shape, ITypeSymbol Reached)> Reached(LocatedRegistration registration, SemanticModel model, CancellationToken cancellationToken)
    {
        if (registration.Implementation is { } made)
        {
            return [("new", made)];
        }

        ExpressionSyntax? result = registration.Result;
        return result switch
        {
            InvocationExpressionSyntax call when model.GetSymbolInfo(call, cancellationToken).Symbol is { } member && LookupMembers.RequestedType(member) is { } aliased
                => [("alias", aliased)],
            LambdaExpressionSyntax or AnonymousMethodExpressionSyntax => MadeIn(result, "maker", model, cancellationToken),
            ConditionalExpressionSyntax or SwitchExpressionSyntax => MadeIn(result, "choice", model, cancellationToken),
            MemberAccessExpressionSyntax access when model.GetSymbolInfo(access, cancellationToken).Symbol?.ContainingType is { } owner
                => [("method-group", owner)],
            _ => [],
        };
    }

    private static IEnumerable<(string Shape, ITypeSymbol Reached)> MadeIn(ExpressionSyntax result, string shape, SemanticModel model, CancellationToken cancellationToken) =>
        result.DescendantNodesAndSelf()
            .OfType<BaseObjectCreationExpressionSyntax>()
            .Select(creation => model.GetTypeInfo(creation, cancellationToken).Type)
            .OfType<ITypeSymbol>()
            .Where(ServiceType.IsDeniceClassOrStruct)
            .Select(type => (shape, type));

    private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol container)
    {
        foreach (ISymbol member in container.GetMembers())
        {
            if (member is INamespaceOrTypeSymbol inner)
            {
                if (inner is INamedTypeSymbol type)
                {
                    yield return type;
                }

                foreach (INamedTypeSymbol nested in TypesIn(inner))
                {
                    yield return nested;
                }
            }
        }
    }

    private static void ReadType(INamedTypeSymbol type, Compilation compilation, (NativeDefinition Definition, IReadOnlyDictionary<string, string> Packages) native, ServiceTraces into, CancellationToken cancellationToken)
    {
        SyntaxReference[] declarations = type.DeclaringSyntaxReferences.Where(reference => !IsGenerated(reference.SyntaxTree.FilePath)).ToArray();
        if (type.IsImplicitlyDeclared || declarations.Length == 0
            || type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface or TypeKind.Enum or TypeKind.Delegate))
        {
            return;
        }

        string name = FieldKinds.NameOf(type);
        string? baseClass = type.BaseType is { } parent && ServiceType.IsDenice(parent.ContainingAssembly) ? FieldKinds.NameOf(parent) : null;
        into.Types.Add(new TypeTrace(
            compilation.AssemblyName!,
            name,
            type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : "-",
            KindOf(type),
            SiteOf(declarations[0].GetSyntax(cancellationToken).GetLocation()),
            baseClass,
            string.Join(';', CategoryRules.Bases(type).Select(FieldKinds.NameOf)),
            string.Join(';', type.AllInterfaces.Select(FieldKinds.NameOf).Order(StringComparer.Ordinal)),
            string.Join(';', type.GetAttributes().Select(attribute => attribute.AttributeClass).OfType<INamedTypeSymbol>().Select(FieldKinds.NameOf).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
            CategoryRules.HandleBase(type, native.Definition)));

        foreach (IFieldSymbol field in type.GetMembers().OfType<IFieldSymbol>().Where(field => !field.IsConst && type.TypeKind != TypeKind.Enum))
        {
            ISymbol declared = field.AssociatedSymbol ?? field;
            if (declared.Locations.FirstOrDefault(location => location.IsInSource && !IsGenerated(location.SourceTree!.FilePath)) is { } at)
            {
                // A primary-constructor parameter the members use is kept in a hidden field named <name>P.
                System.Text.RegularExpressions.Match hidden = CapturedName().Match(declared.Name);
                bool captured = field.IsImplicitlyDeclared && hidden.Success;
                string fieldName = captured ? hidden.Groups["name"].Value : declared.Name;
                into.Libraries.UnionWith(LibrariesIn(field.Type, native));
                into.Fields.Add(FieldOf(native.Definition, name, fieldName, field.Type, field.IsStatic, field.IsStatic && (!field.IsReadOnly || IsMutableCollection(field.Type)), captured, at));
            }
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex("^<(?<name>[^>]+)>P$", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial System.Text.RegularExpressions.Regex CapturedName();

    private static FieldTrace FieldOf(NativeDefinition definition, string owner, string name, ITypeSymbol type, bool isStatic, bool isStaticMutable, bool captured, Location at)
    {
        ITypeSymbol[] parts = FieldKinds.Parts(type).ToArray();
        string Names(Func<ITypeSymbol, bool> which) => string.Join(';', parts.Where(which).Select(FieldKinds.NameOf).Distinct(StringComparer.Ordinal));
        return new FieldTrace(
            owner,
            name,
            isStatic,
            isStaticMutable,
            captured,
            string.Join(';', parts.Select(FieldKinds.NameOf)),
            FieldKinds.Of(type, definition),
            $"{definition.IsNativeForResourceDisposability(type)}/{definition.IsNativeForBoundaryCrossing(type)}",
            Names(part => ServiceType.IsDeniceClassOrStruct(part) && !part.IsRecord),
            Names(ServiceType.IsDeniceClassOrStruct),
            CategoryRules.Releasable(type, definition),
            SiteOf(at));
    }

    // The package types in a field's type tree, each as the one definition of native reads it.
    private static IEnumerable<LibraryTrace> LibrariesIn(ITypeSymbol fieldType, (NativeDefinition Definition, IReadOnlyDictionary<string, string> Packages) native) =>
        FieldKinds.Parts(fieldType)
            .OfType<INamedTypeSymbol>()
            .Select(part => part.OriginalDefinition)
            .Where(part => part.ContainingAssembly is { } assembly && native.Packages.ContainsKey(assembly.Identity.Name))
            .Select(part => LibraryOf(part, native.Packages[part.ContainingAssembly.Identity.Name], native.Definition));

    private static LibraryTrace LibraryOf(INamedTypeSymbol type, string package, NativeDefinition definition)
    {
        NativeReading reading = definition.Explain(type);
        return new LibraryTrace(
            FieldKinds.NameOf(type),
            package,
            reading.Kind.ToString(),
            reading.Disposability.ToString(),
            reading.Boundary.ToString(),
            string.Join("; ", reading.Checks.Where(check => check.Result).Select(check => check.ToString())));
    }

    private static void ReadNode(SyntaxNode node, SemanticModel model, ServiceTraces into, CancellationToken cancellationToken)
    {
        if (node is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or MemberAccessExpressionSyntax)
            || (node is MemberAccessExpressionSyntax && node.Parent is InvocationExpressionSyntax call && call.Expression == node))
        {
            return;
        }

        string owner = node.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault() is { } declaration
            && model.GetDeclaredSymbol(declaration, cancellationToken) is INamedTypeSymbol declared
                ? FieldKinds.NameOf(declared)
                : "-";
        ISymbol? container = model.GetEnclosingSymbol(node.SpanStart, cancellationToken);
        bool inRegister = RegisterMethod.Enclosing(container) is not null;
        string member = Outermost(container)?.Name ?? "-";
        string site = SiteOf(node.GetLocation());

        if (node is BaseObjectCreationExpressionSyntax && !inRegister
            && model.GetTypeInfo(node, cancellationToken).Type is { } made && ServiceType.IsDeniceClassOrStruct(made))
        {
            into.News.Add(new NewTrace(owner, member, FieldKinds.NameOf(made), site));
        }

        IOperation? operation = model.GetOperation(node, cancellationToken);
        if (operation is IFunctionPointerInvocationOperation && node is InvocationExpressionSyntax invocation)
        {
            into.Uses.Add(new UseTrace(owner, member, UseKinds.Native, invocation.Expression.ToString(), inRegister, site));
            return;
        }

        if (model.GetSymbolInfo(node, cancellationToken).Symbol is not { Kind: SymbolKind.Method or SymbolKind.Property or SymbolKind.Field or SymbolKind.Event } symbol)
        {
            return;
        }

        if (LookupMembers.ServiceLookupRequest(symbol, out bool isAll) is { } requested)
        {
            into.Lookups.Add(new LookupTrace(owner, member, FieldKinds.NameOf(requested), isAll, inRegister, site));
        }
        else if (UseKindOf(operation, symbol) is { } kind)
        {
            string target = symbol.ContainingType is { } type ? $"{FieldKinds.NameOf(type)}.{symbol.Name}" : symbol.Name;
            into.Uses.Add(new UseTrace(owner, member, kind, target, inRegister, site));
        }
    }

    // What a call on the symbol is: native code (the analyzers' one definition, NativeInteropUse.IsNativeMemberUse), file,
    // network or process I/O, a thread or timer made, the environment or the console; null for anything else.
    private static string? UseKindOf(IOperation? operation, ISymbol symbol)
    {
        if (symbol.ContainingType is not { } type)
        {
            return null;
        }

        if (NativeInteropUse.IsNativeMemberUse(operation, symbol, type))
        {
            return UseKinds.Native;
        }

        string name = FieldKinds.NameOf(type);
        return true switch
        {
            _ when FieldKinds.IsIn(type, KnownNamespaces.SystemIO) && FileTypes.Contains(type.Name, StringComparer.Ordinal) => UseKinds.File,
            _ when FieldKinds.IsIn(type, "System.Net") => UseKinds.Network,
            _ when name.StartsWith("System.Diagnostics.Process", StringComparison.Ordinal) => UseKinds.Process,
            _ when string.Equals(name, "System.Environment", StringComparison.Ordinal) => UseKinds.Environment,
            _ when string.Equals(name, "System.Console", StringComparison.Ordinal) => UseKinds.Console,
            _ when name is "System.Threading.Thread" or "System.Threading.Timer" && symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } => UseKinds.Thread,
            _ => null,
        };
    }

    // The member a lambda or local function is written in.
    private static ISymbol? Outermost(ISymbol? symbol)
    {
        while (symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            symbol = symbol.ContainingSymbol;
        }

        return symbol;
    }

    private static bool IsMutableCollection(ITypeSymbol type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Class }
        && (FieldKinds.IsIn(type, "System.Collections.Generic") || FieldKinds.IsIn(type, "System.Collections.Concurrent"));

    private static string KindOf(INamedTypeSymbol type) => type switch
    {
        { TypeKind: TypeKind.Interface } => "interface",
        { TypeKind: TypeKind.Enum } => "enum",
        { TypeKind: TypeKind.Delegate } => "delegate",
        { IsRecord: true, TypeKind: TypeKind.Struct } => "record-struct",
        { IsRecord: true } => "record",
        { TypeKind: TypeKind.Struct } => "struct",
        { IsStatic: true } => "static",
        { IsAbstract: true } => "abstract",
        { IsSealed: true } => "sealed",
        _ => "class",
    };
}
