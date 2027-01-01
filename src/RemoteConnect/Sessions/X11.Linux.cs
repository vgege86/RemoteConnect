using System.Runtime.InteropServices;

namespace RemoteConnect.Sessions;

/// <summary>Conexión propia a X11 para ajustar la ventana que FreeRDP crea dentro de la nuestra.</summary>
internal sealed partial class X11 : IDisposable
{
    private const string Lib = "libX11.so.6";
    private const int RevertToParent = 2;
    private const int IsViewable = 2;

    private const uint InputOnly = 2;
    private const uint MaxSize = 16384;

    private nint _display = XOpenDisplay(null);
    private nint _shield;

    public nint FindChild(nint parent)
    {
        if (_display == 0 || XQueryTree(_display, parent, out _, out _, out var children, out var count) == 0)
            return 0;
        nint child = 0;
        for (var i = 0; i < count && child == 0; i++)
        {
            if (Marshal.ReadIntPtr(children, i * nint.Size) is var window && window != _shield)
                child = window;
        }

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

    /// <summary>
    /// Pone o quita una ventana invisible por encima de las que haya en <paramref name="parent"/>. Mientras está, los clics
    /// y las teclas llegan a la ventana de la aplicación: X11 entrega las teclas a la que hay bajo el puntero, aunque se
    /// esté escribiendo en otra parte.
    /// </summary>
    public void SetShield(nint parent, bool visible)
    {
        if (_display == 0 || visible == (_shield != 0))
            return;
        if (visible)
        {
            _shield = XCreateWindow(_display, parent, 0, 0, MaxSize, MaxSize, 0, 0, InputOnly, 0, 0, 0);
            _ = XMapRaised(_display, _shield);
        }
        else
        {
            _ = XDestroyWindow(_display, _shield);
            _shield = 0;
        }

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
    private static partial nint XCreateWindow(nint display, nint parent, int x, int y, uint width, uint height, uint border,
        int depth, uint windowClass, nint visual, nuint valueMask, nint attributes);

    [LibraryImport(Lib)]
    private static partial int XMapRaised(nint display, nint window);

    [LibraryImport(Lib)]
    private static partial int XDestroyWindow(nint display, nint window);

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
