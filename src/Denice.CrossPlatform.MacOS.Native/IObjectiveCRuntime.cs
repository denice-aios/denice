// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The Objective-C runtime (<c>libobjc</c>): class and selector lookup, and every <c>objc_msgSend</c> shape the macOS
/// adapters send. It is the one owner of <c>libobjc</c> in the native owner table, so every Objective-C message — to Metal,
/// Core Animation, AppKit, AVFoundation or Foundation — goes through it. Each overload is one native call signature; the
/// receiver is a raw reference (borrowed or autoreleased) or a <see cref="RetainedObject"/> (owned). It also owns
/// Foundation's <c>NSLog</c>, which logs an <c>NSString</c> it creates, and libSystem's <c>free</c> and
/// <c>_NSConcreteGlobalBlock</c>, which method lists and global blocks need.
/// </summary>
internal interface IObjectiveCRuntime
{
    /// <summary>Looks up an Objective-C class by name.</summary>
    /// <param name="name">The class name.</param>
    /// <returns>The class, or zero when no such class is loaded.</returns>
    nint Class(string name);

    /// <summary>Registers an Objective-C selector name.</summary>
    /// <param name="name">The selector name.</param>
    /// <returns>The selector.</returns>
    nint Selector(string name);

    /// <summary>Takes ownership of a retained object, released with <c>release</c> on any thread.</summary>
    /// <param name="value">The retained reference.</param>
    /// <returns>The owning handle.</returns>
    RetainedObject Own(nint value);

    /// <summary>Takes ownership of a retained AppKit or Core Animation object, released with <c>release</c> on the main thread.</summary>
    /// <param name="value">The retained reference.</param>
    /// <returns>The owning handle.</returns>
    RetainedObject OwnOnMainThread(nint value);

    /// <summary>Releases a retained object now; zero is ignored.</summary>
    /// <param name="value">The retained reference.</param>
    void Release(nint value);

    /// <summary>Creates an autoreleased <c>NSString</c> from text.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The string.</returns>
    nint NewString(string text);

    /// <summary>Writes one line to the system log (Foundation <c>NSLog</c>), exactly as given: no format substitution.</summary>
    /// <param name="text">The line.</param>
    void Log(string text);

    /// <summary>Creates an autoreleased <c>NSNumber</c>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The number.</returns>
    nint NewNumber(long value);

    /// <summary>Reads an <c>NSString</c> as managed text.</summary>
    /// <param name="value">The string, or zero.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    string? ReadString(nint value);

    /// <summary>Sends a selector, named as text, with no argument.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector name.</param>
    /// <returns>The result.</returns>
    nint Call(nint receiver, string selector);

    /// <summary>Sends a selector, named as text, with one pointer-sized argument.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector name.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The result.</returns>
    nint Call(nint receiver, string selector, nint argument);

    /// <summary>Sends a selector, named as text, with no argument to an owned receiver.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector name.</param>
    /// <returns>The result.</returns>
    nint Call(RetainedObject receiver, string selector);

    /// <summary>Sends a selector, named as text, with one pointer-sized argument to an owned receiver.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector name.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The result.</returns>
    nint Call(RetainedObject receiver, string selector, nint argument);

    /// <summary>Sends a message with two pointer-sized arguments.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The first argument.</param>
    /// <param name="second">The second argument.</param>
    /// <returns>The result.</returns>
    nint Send(nint receiver, nint selector, nint first, nint second);

    /// <summary>Sends a message with an owned first argument and a pointer-sized second argument.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The owned first argument.</param>
    /// <param name="second">The second argument.</param>
    /// <returns>The result.</returns>
    nint Send(nint receiver, nint selector, RetainedObject first, nint second);

    /// <summary>Sends a message with an owned first argument and a 64-bit unsigned second argument (<c>encodeSignalEvent:value:</c>).</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The owned first argument.</param>
    /// <param name="value">The 64-bit unsigned second argument.</param>
    void Send(nint receiver, nint selector, RetainedObject first, ulong value);

    /// <summary>Sends a message with two pointer-sized arguments and an <c>NSError**</c> out argument.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The first argument.</param>
    /// <param name="second">The second argument.</param>
    /// <param name="error">The error, or zero.</param>
    /// <returns>The result.</returns>
    nint Send(nint receiver, nint selector, nint first, nint second, out nint error);

    /// <summary>Sends a message with one owned argument to an owned receiver.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The owned argument.</param>
    /// <returns>The result.</returns>
    nint Send(RetainedObject receiver, nint selector, RetainedObject argument);

    /// <summary>Sends a message with three pointer-sized arguments to an owned receiver.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The first argument.</param>
    /// <param name="second">The second argument.</param>
    /// <param name="third">The third argument.</param>
    /// <returns>The result.</returns>
    nint Send(RetainedObject receiver, nint selector, nint first, nint second, nint third);

    /// <summary>Sends a message whose one argument is a size to an owned receiver.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="size">The size.</param>
    void Send(RetainedObject receiver, nint selector, CocoaSize size);

    /// <summary>Sends a message whose one argument is a Core Media time to an owned receiver.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="time">The time.</param>
    void Send(RetainedObject receiver, nint selector, PresentationTime time);

    /// <summary>Sends a message taking a rectangle, two unsigned integers and a BOOL (<c>initWithContentRect:styleMask:backing:defer:</c>).</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="rect">The rectangle.</param>
    /// <param name="first">The first unsigned integer.</param>
    /// <param name="second">The second unsigned integer.</param>
    /// <param name="flag">The BOOL byte.</param>
    /// <returns>The result.</returns>
    nint Send(nint receiver, nint selector, CocoaRect rect, nuint first, nuint second, byte flag);

    /// <summary>Sends a message taking three unsigned integers and a BOOL (<c>texture2DDescriptorWithPixelFormat:width:height:mipmapped:</c>).</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The first unsigned integer.</param>
    /// <param name="second">The second unsigned integer.</param>
    /// <param name="third">The third unsigned integer.</param>
    /// <param name="flag">The BOOL byte.</param>
    /// <returns>The result.</returns>
    nint Send(nint receiver, nint selector, nuint first, nuint second, nuint third, byte flag);

    /// <summary>Sends a message with three pointer-sized arguments.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The first argument.</param>
    /// <param name="second">The second argument.</param>
    /// <param name="third">The third argument.</param>
    /// <returns>The result, or an unspecified value for a void method.</returns>
    nint Send(nint receiver, nint selector, nint first, nint second, nint third);

    /// <summary>Sends a message with four pointer-sized arguments (<c>addObserverForName:object:queue:usingBlock:</c>).</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The first argument.</param>
    /// <param name="second">The second argument.</param>
    /// <param name="third">The third argument.</param>
    /// <param name="fourth">The fourth argument.</param>
    /// <returns>The result, or an unspecified value for a void method.</returns>
    nint Send(nint receiver, nint selector, nint first, nint second, nint third, nint fourth);

    /// <summary>Sends a message whose arguments are an object, a range and an object (a delegate's word-range event).</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="first">The first object.</param>
    /// <param name="range">The range.</param>
    /// <param name="second">The second object.</param>
    void Send(nint receiver, nint selector, nint first, CocoaRange range, nint second);

    /// <summary>Reads an Objective-C BOOL without interpreting unused return-register bits.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns><see langword="true"/> when the BOOL byte is non-zero.</returns>
    bool SendBool(nint receiver, nint selector);

    /// <summary>Sends a message with one pointer-sized argument and reads its BOOL result.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns><see langword="true"/> when the BOOL byte is non-zero.</returns>
    bool SendBool(nint receiver, nint selector, nint argument);

    /// <summary>Reads an Objective-C BOOL of an owned receiver.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns><see langword="true"/> when the BOOL byte is non-zero.</returns>
    bool SendBool(RetainedObject receiver, nint selector);

    /// <summary>Sends a message with one pointer-sized argument to an owned receiver and reads its BOOL result.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns><see langword="true"/> when the BOOL byte is non-zero.</returns>
    bool SendBool(RetainedObject receiver, nint selector, nint argument);

    /// <summary>Sends a message with one owned argument to an owned receiver and reads its BOOL result.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The owned argument.</param>
    /// <returns><see langword="true"/> when the BOOL byte is non-zero.</returns>
    bool SendBool(RetainedObject receiver, nint selector, RetainedObject argument);

    /// <summary>Sends a message with an owned argument and a Core Media time to an owned receiver and reads its BOOL result.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The owned argument.</param>
    /// <param name="time">The time.</param>
    /// <returns><see langword="true"/> when the BOOL byte is non-zero.</returns>
    bool SendBool(RetainedObject receiver, nint selector, RetainedObject argument, PresentationTime time);

    /// <summary>Reads an Objective-C floating-point property of an owned receiver.</summary>
    /// <param name="receiver">The owned receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The value.</returns>
    double SendDouble(RetainedObject receiver, nint selector);

    /// <summary>Reads an Objective-C floating-point property.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The value.</returns>
    double SendDouble(nint receiver, nint selector);

    /// <summary>Reads an Objective-C property that returns a point.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The point.</returns>
    CocoaPoint SendPoint(nint receiver, nint selector);

    /// <summary>Looks up a registered Objective-C protocol by name.</summary>
    /// <param name="name">The protocol name.</param>
    /// <returns>The protocol, or zero when no such protocol is registered.</returns>
    nint Protocol(string name);

    /// <summary>Creates a new Objective-C class under a superclass; it is usable once registered.</summary>
    /// <param name="superclass">The superclass.</param>
    /// <param name="name">The new class name.</param>
    /// <returns>The class, or zero when a class with that name already exists.</returns>
    nint AllocateClass(nint superclass, string name);

    /// <summary>Registers a class created by <see cref="AllocateClass"/>.</summary>
    /// <param name="cls">The class.</param>
    void RegisterClass(nint cls);

    /// <summary>Adds a method implementation to a class.</summary>
    /// <param name="cls">The class.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="implementation">The unmanaged implementation.</param>
    /// <param name="types">The Objective-C type encoding.</param>
    /// <returns><see langword="true"/> when the method was added.</returns>
    bool AddMethod(nint cls, nint selector, nint implementation, string types);

    /// <summary>Declares that a class conforms to a protocol.</summary>
    /// <param name="cls">The class.</param>
    /// <param name="protocol">The protocol.</param>
    /// <returns><see langword="true"/> when the protocol was added.</returns>
    bool AddProtocol(nint cls, nint protocol);

    /// <summary>Sends a message with one pointer-sized argument to the superclass implementation (<c>objc_msgSendSuper</c>).</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="superclass">The superclass whose implementation runs.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    void SendSuper(nint receiver, nint superclass, nint selector, nint argument);

    /// <summary>Reads an Objective-C property that returns a rectangle, using the struct-return convention of the running architecture.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The rectangle.</returns>
    CocoaRect SendRect(nint receiver, nint selector);

    /// <summary>Reads an Objective-C property that returns a range.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The range.</returns>
    CocoaRange SendRange(nint receiver, nint selector);

    /// <summary>Looks up a class's instance method (<c>class_getInstanceMethod</c>).</summary>
    /// <param name="cls">The class.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The method, or zero when the class has none for the selector.</returns>
    nint InstanceMethod(nint cls, nint selector);

    /// <summary>Gets the implementation dispatch reaches for a selector (<c>class_getMethodImplementation</c>).</summary>
    /// <param name="cls">The class.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The implementation.</returns>
    nint MethodImplementation(nint cls, nint selector);

    /// <summary>
    /// Replaces every listed method entry of each selector in a class's own method list, including the entries categories
    /// added, that does not already have its replacement.
    /// </summary>
    /// <param name="cls">The class.</param>
    /// <param name="replacements">Each selector and its replacement implementation.</param>
    /// <returns>Each entry replaced, with the implementation it had before.</returns>
    IReadOnlyList<ReplacedMethod> ReplaceMethods(nint cls, IReadOnlyList<MethodReplacement> replacements);

    /// <summary>Puts back the implementation each entry had before <see cref="ReplaceMethods"/> replaced it.</summary>
    /// <param name="replaced">The entries <see cref="ReplaceMethods"/> returned.</param>
    void RestoreMethods(IReadOnlyList<ReplacedMethod> replaced);

    /// <summary>
    /// Creates a global block (one Objective-C never copies or releases) whose invoke function is <paramref name="invoke"/>.
    /// The caller owns it: it lives until <see cref="FreeGlobalBlock"/> frees it, which only its owner does once nothing can
    /// call it any more.
    /// </summary>
    /// <param name="invoke">The unmanaged invoke function, taking the block first.</param>
    /// <param name="signature">The block's Objective-C type encoding.</param>
    /// <returns>The block.</returns>
    nint GlobalBlock(nint invoke, string signature);

    /// <summary>Frees a block <see cref="GlobalBlock"/> made (and its descriptor and signature with it). Zero does nothing.</summary>
    /// <param name="block">The block.</param>
    void FreeGlobalBlock(nint block);
}
