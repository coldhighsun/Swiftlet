using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Swiftlet.Desktop.Hosting;

/// <summary>
/// Reads whether the system asks applications to hold back animations (reduce motion on macOS). Windows and Linux are
/// not read: the Windows flag is also off for a remote desktop session or a performance mode, where the user never asked
/// for it, and Linux has no common setting.
/// </summary>
public static class SystemMotion
{
    /// <summary>
    /// The Objective-C runtime library.
    /// </summary>
    private const string ObjC = "/usr/lib/libobjc.dylib";

    /// <summary>
    /// Whether a failed query was recorded already.
    /// </summary>
    private static bool _failureLogged;

    /// <summary>
    /// Decides whether the interface is animated: the user's own choice and the system's wish must both allow it.
    /// </summary>
    /// <param name="enabledBySetting">Whether the application's setting allows animations.</param>
    /// <param name="systemReducesMotion">Whether the system asks to reduce motion.</param>
    /// <returns><see langword="true"/> when the interface may animate.</returns>
    public static bool Effective(bool enabledBySetting, bool systemReducesMotion) => enabledBySetting && !systemReducesMotion;

    /// <summary>
    /// Asks the system whether it wants less motion. A failure to ask counts as no, because the setting of the
    /// application still applies.
    /// </summary>
    /// <param name="logger">Records a failed query; optional.</param>
    /// <returns><see langword="true"/> when the system asks to reduce motion.</returns>
    public static bool Reduces(ILogger? logger = null)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var workspace = objc_msgSend(WithUtf8("NSWorkspace", objc_getClass), WithUtf8("sharedWorkspace", sel_registerName));
                return objc_msgSendBool(workspace, WithUtf8("accessibilityDisplayShouldReduceMotion", sel_registerName)) != 0;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Without the runtime or the call the preference cannot be read; the setting of the application decides. It is
            // asked at every activation of the window, so the failure is recorded once.
            if (!_failureLogged)
            {
                _failureLogged = true;
                logger?.LogWarning(ex, "The system's reduce motion preference could not be read");
            }
        }

        return false;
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
    /// Sends a message that answers with an object.
    /// </summary>
    /// <param name="target">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The result.</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend(IntPtr target, IntPtr selector);

    /// <summary>
    /// Sends a message that answers with a truth value (<c>BOOL</c>, one byte).
    /// </summary>
    /// <param name="target">The receiver.</param>
    /// <param name="selector">The selector.</param>
    /// <returns>The result; zero means no.</returns>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte objc_msgSendBool(IntPtr target, IntPtr selector);
}
