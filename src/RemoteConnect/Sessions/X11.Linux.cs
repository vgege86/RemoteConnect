using System.Runtime.InteropServices;

namespace RemoteConnect.Sessions;

/// <summary>Conexión propia a X11 para ajustar la ventana que FreeRDP crea dentro de la nuestra.</summary>
internal sealed partial class X11 : IDisposable
{
    private const string Lib = "libX11.so.6";
    private const int RevertToParent = 2;
    private const int IsViewable = 2;

    private nint _display = XOpenDisplay(null);

    public nint FindChild(nint window)
    {
        if (_display == 0 || XQueryTree(_display, window, out _, out _, out var children, out var count) == 0)
            return 0;
        var child = count > 0 ? Marshal.ReadIntPtr(children) : 0;
        if (children != 0)
            _ = XFree(children);
        return child;
    }

    public (int Width, int Height) GetSize(nint window) =>
        _display != 0 && XGetGeometry(_display, window, out _, out _, out _, out var width, out var height, out _, out _) != 0
            ? ((int)width, (int)height)
            : default;

    public void Resize(nint window, int width, int height)
    {
        _ = XMoveResizeWindow(_display, window, 0, 0, (uint)width, (uint)height);
        _ = XFlush(_display);
    }

    public void Focus(nint window)
    {
        // Dar el foco a una ventana oculta es un error de X11.
        if (_display == 0 || XGetWindowAttributes(_display, window, out var attributes) == 0 || attributes.MapState != IsViewable)
            return;
        _ = XSetInputFocus(_display, window, RevertToParent, 0);
        _ = XFlush(_display);
    }

    /// <summary><c>null</c> si falta la extensión XScreenSaver.</summary>
    public TimeSpan? GetIdleTime()
    {
        try
        {
            return _display != 0 && XScreenSaverQueryInfo(_display, XDefaultRootWindow(_display), out var info) != 0
                ? TimeSpan.FromMilliseconds(info.Idle)
                : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_display != 0)
            _ = XCloseDisplay(_display);
        _display = 0;
    }

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XOpenDisplay(string? name);

    [LibraryImport(Lib)]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport(Lib)]
    private static partial int XFree(nint data);

    [LibraryImport(Lib)]
    private static partial int XFlush(nint display);

    [LibraryImport(Lib)]
    private static partial int XQueryTree(
        nint display, nint window, out nint root, out nint parent, out nint children, out uint count);

    [LibraryImport(Lib)]
    private static partial int XGetGeometry(
        nint display, nint window, out nint root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);

    [LibraryImport(Lib)]
    private static partial int XMoveResizeWindow(nint display, nint window, int x, int y, uint width, uint height);

    [LibraryImport(Lib)]
    private static partial int XSetInputFocus(nint display, nint window, int revertTo, nint time);

    [LibraryImport(Lib)]
    private static partial int XGetWindowAttributes(nint display, nint window, out WindowAttributes attributes);

    [LibraryImport(Lib)]
    private static partial nint XDefaultRootWindow(nint display);

    [LibraryImport("libXss.so.1")]
    private static partial int XScreenSaverQueryInfo(nint display, nint drawable, out ScreenSaverInfo info);

    /// <summary>XScreenSaverInfo</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenSaverInfo
    {
        public nint Window;
        public int State, Kind;
        public nuint TilOrSince, Idle, EventMask;
    }

    /// <summary>XWindowAttributes; solo se usa <c>map_state</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowAttributes
    {
        public int X, Y, Width, Height, BorderWidth, Depth;
        public nint Visual, Root;
        public int Class, BitGravity, WinGravity, BackingStore;
        public nuint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nint Colormap;
        public int MapInstalled, MapState;
        public nint AllEventMasks, YourEventMask, DoNotPropagateMask;
        public int OverrideRedirect;
        public nint Screen;
    }
}
