// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Analyzers;

/// <summary>What kind of type a type is, for the native questions (<see cref="NativeDefinition.KindOf"/>).</summary>
internal enum NativeKind
{
    /// <summary>None of the kinds below: plain managed data or a plain managed object.</summary>
    PlainData,

    /// <summary>A delegate: always this kind, never native.</summary>
    Delegate,

    /// <summary>An exception: derives from <c>System.Exception</c>.</summary>
    Exception,

    /// <summary>A struct other than <c>nint</c>, <c>nuint</c> and <c>GCHandle</c>: a copy, never native.</summary>
    CopyStruct,

    /// <summary><c>nint</c> or <c>nuint</c>.</summary>
    RawValue,

    /// <summary>A pointer or a function pointer.</summary>
    Pointer,

    /// <summary>A <c>SafeHandle</c> or <c>CriticalHandle</c>.</summary>
    SafeHandle,

    /// <summary>A <c>GCHandle</c> or <c>GCHandle&lt;T&gt;</c>.</summary>
    GCHandle,

    /// <summary>Denice's <c>Handle</c>: judged by the type it boxes.</summary>
    HandleBox,

    /// <summary>A <c>ComWrappers</c>: a factory and cache, itself managed.</summary>
    ComWrappers,

    /// <summary>A COM interface (<c>[ComImport]</c> or <c>[GeneratedComInterface]</c>).</summary>
    ComInterface,

    /// <summary>A managed object native code holds and calls: a <c>[GeneratedComClass]</c> class, a class with a
    /// <c>GCHandle</c> field, or a class with a registry of its own instances and unmanaged callback delegate fields.</summary>
    ManagedSeenByNative,

    /// <summary>A class with a raw native field and a release its holder can call (<c>IDisposable</c>).</summary>
    NativeProxy,

    /// <summary>A class with a raw native field, no release its holder can call, and a finalizer that releases it.</summary>
    NativeReleasedByLibrary,

    /// <summary>A class with a raw native field, no release its holder can call and no finalizer: never released.</summary>
    NativeNeverReleased,

    /// <summary>An interface or abstract class: judged by its concrete implementers in its own assembly when they all
    /// agree; otherwise, or with none there, decided by what is assigned.</summary>
    Abstract,
}
