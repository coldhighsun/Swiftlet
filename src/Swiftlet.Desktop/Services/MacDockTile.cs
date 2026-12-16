using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Swiftlet.Desktop.Services;

/// <summary>
/// The Dock tile of the running application, reached through the Objective-C runtime because Avalonia has no API for it.
/// Call it on the UI thread only.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacDockTile(ILogger<MacDockTile>? logger = null) : IDockTile
{
    /// <summary>
    /// The Objective-C runtime library.
    /// </summary>
    private const string ObjC = "/usr/lib/libobjc.dylib";

    /// <summary>
    /// The attention request that bounces the icon once (<c>NSInformationalRequest</c>).
    /// </summary>
    private const long InformationalRequest = 10;

    /// <summary>
    /// The logger.
    /// </summary>
    private readonly ILogger _logger = logger ?? NullLogger<MacDockTile>.Instance;

    /// <inheritdoc />
    public void SetBadge(string? label)
    {
        try
        {
            var tile = Send(SharedApplication(), "dockTile");
            var text = label is null ? IntPtr.Zero : NewString(label);
            SendArg(tile, "setBadgeLabel:", text);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Without the runtime the Dock cannot be reached; the badge is a courtesy, so it is only logged.
            _logger.LogWarning(ex, "The Dock badge could not be set.");
        }
    }

    /// <inheritdoc />
    public void RequestAttention()
    {
        try
        {
            SendLong(SharedApplication(), "requestUserAttention:", InformationalRequest);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // The same courtesy as the badge.
            _logger.LogWarning(ex, "The Dock icon could not be asked to bounce.");
        }
    }

    /// <summary>
    /// Gets the shared <c>NSApplication</c>.
    /// </summary>
    /// <returns>The object.</returns>
    private static IntPtr SharedApplication()
    {
        return Send(FindClass("NSApplication"), "sharedApplication");
    }

    /// <summary>
    /// Finds an Objective-C class by name.
    /// </summary>
    /// <param name="name">The class name.</param>
    /// <returns>The class.</returns>
    private static IntPtr FindClass(string name)
    {
        return WithUtf8(name, objc_getClass);
    }

    /// <summary>
    /// Registers a selector name.
    /// </summary>
    /// <param name="name">The selector name.</param>
    /// <returns>The selector.</returns>
    private static IntPtr Selector(string name)
    {
        return WithUtf8(name, sel_registerName);
    }

    /// <summary>
    /// Passes a text as a temporary UTF-8 string to a native call.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="call">The call; it must not keep the pointer.</param>
    /// <returns>What the call returned.</returns>
    private static IntPtr WithUtf8(string text, Func<IntPtr, IntPtr> call)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            return call(utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    /// <summary>
    /// Creates an <c>NSString</c> (autoreleased) from a text.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The object.</returns>
    private static IntPtr NewString(string text)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            return SendArg(FindClass("NSString"), "stringWithUTF8String:", utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    /// <summary>
    /// Sends a message without arguments.
    /// </summary>
    /// <param name="target">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The result.</returns>
    private static IntPtr Send(IntPtr target, string selector)
    {
        return objc_msgSend(target, Selector(selector));
    }

    /// <summary>
    /// Sends a message with one pointer argument.
    /// </summary>
    /// <param name="target">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The result.</returns>
    private static IntPtr SendArg(IntPtr target, string selector, IntPtr argument)
    {
        return objc_msgSend(target, Selector(selector), argument);
    }

    /// <summary>
    /// Sends a message with one integer argument.
    /// </summary>
    /// <param name="target">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The result.</returns>
    private static IntPtr SendLong(IntPtr target, string selector, long argument)
    {
        return objc_msgSend(target, Selector(selector), argument);
    }

    /// <summary>
    /// Finds an Objective-C class.
    /// </summary>
    /// <param name="name">The class name.</param>
    /// <returns>The class.</returns>
    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr objc_getClass(IntPtr name);

    /// <summary>
    /// Registers a selector name.
    /// </summary>
    /// <param name="name">The selector name.</param>
    /// <returns>The selector.</returns>
    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr sel_registerName(IntPtr name);

    /// <summary>
    /// Sends a message without arguments.
    /// </summary>
    /// <param name="target">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The result.</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend(IntPtr target, IntPtr selector);

    /// <summary>
    /// Sends a message with a pointer argument.
    /// </summary>
    /// <param name="target">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The result.</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend(IntPtr target, IntPtr selector, IntPtr argument);

    /// <summary>
    /// Sends a message with an integer argument.
    /// </summary>
    /// <param name="target">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <param name="argument">The argument.</param>
    /// <returns>The result.</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend(IntPtr target, IntPtr selector, long argument);
}
