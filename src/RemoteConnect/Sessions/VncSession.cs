using System.Net.Sockets;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Core.Vnc;

namespace RemoteConnect.Sessions;

/// <summary>Sesión VNC dibujada por la propia aplicación.</summary>
internal sealed class VncSession : Control, IRemoteSession
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    private readonly ConnectionProfile _connection;
    private readonly string? _password;
    private readonly SessionServices _services;
    private readonly Endpoint _endpoint;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly DispatcherTimer _resizeTimer;
    private readonly Dictionary<PhysicalKey, uint> _pressedKeys = [];
    private RfbClient? _client;
    private WriteableBitmap? _bitmap;
    private Rect _imageArea;
    private PixelSize _requestedSize;
    private string? _lastClipboard;
    private bool _altGr;
    private bool _started;
    private Window? _window;
    private bool _ended;
    private bool _wasResizable;
    private int _updatePending;

    public VncSession(ConnectionProfile connection, string? password, SessionServices services, Endpoint endpoint)
    {
        _connection = connection;
        _password = password;
        _services = services;
        _endpoint = endpoint;
        Focusable = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        // Mientras se arrastra el borde de la ventana no se pide cada tamaño intermedio.
        _resizeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Normal, (_, _) => RequestSize());
        _resizeTimer.Stop();
    }

    public event Action? Connected;

    public event Action<SessionEnd>? Ended;

    public Control View => this;

    public void FocusRemote() => Focus();

    public void Disconnect()
    {
        _ended = true;
        _resizeTimer.Stop();
        _cancellation.Cancel();
        _client?.Dispose();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
            _window.Activated += OnWindowActivated;
        if (_started)
            return;
        _started = true;
        _ = RunAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null)
            _window.Activated -= OnWindowActivated;
        _window = null;
    }

    private async Task RunAsync()
    {
        var connected = false;
        SessionEnd end;
        using var tcp = new TcpClient();
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token))
            {
                timeout.CancelAfter(ConnectTimeout);
                await tcp.ConnectAsync(_endpoint.Host, _endpoint.Port, timeout.Token);
            }

            tcp.NoDelay = true;
            tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            _client = new RfbClient(tcp.GetStream(), AskPasswordAsync);
            _client.Connected += () => Dispatcher.UIThread.Post(() =>
            {
                connected = true;
                Connected?.Invoke();
                _ = SendClipboardAsync();
            });
            _client.Updated += OnUpdated;
            _client.CursorChanged += cursor => Dispatcher.UIThread.Post(() => ShowCursor(cursor));
            _client.ClipboardReceived += text => Dispatcher.UIThread.Post(() => _ = ReceiveClipboardAsync(text));
            await Task.Run(_client.RunAsync);
            end = new SessionEnd(null);
        }
        catch (RfbCancelledException)
        {
            end = new SessionEnd(null);
        }
        catch (RfbException ex)
        {
            end = new SessionEnd(ex.Message);
        }
        catch (SocketException ex)
        {
            end = new SessionEnd(SessionServices.Describe(ex, _connection));
        }
        catch (OperationCanceledException)
        {
            end = new SessionEnd(SessionServices.TimedOut(_connection));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            end = new SessionEnd(connected ? "Se ha cortado la conexión con el servidor." : "El servidor ha cerrado la conexión sin dar un motivo.",
                Unreachable: !connected);
        }

        if (_ended)
            return;
        Disconnect();
        Ended?.Invoke(end);
    }

    private async Task<string?> AskPasswordAsync() =>
        _password ?? await Dispatcher.UIThread.InvokeAsync(() => _services.AskSecret(_connection.Name, "Contraseña de VNC"));

    // ---- Imagen ----

    /// <summary>Llega en el hilo de red. Si la interfaz va por detrás se dibuja solo la última imagen.</summary>
    private void OnUpdated()
    {
        if (Interlocked.Exchange(ref _updatePending, 1) == 0)
            Dispatcher.UIThread.Post(UpdateBitmap, DispatcherPriority.Render);
    }

    private void UpdateBitmap()
    {
        Interlocked.Exchange(ref _updatePending, 0);
        if (_client is not { } client || _ended)
            return;

        var framebuffer = client.Framebuffer;
        lock (framebuffer.SyncRoot)
        {
            var size = new PixelSize(framebuffer.Width, framebuffer.Height);
            if (_bitmap?.PixelSize != size)
            {
                _bitmap?.Dispose();
                _bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Opaque);
            }

            using var target = _bitmap.Lock();
            var pixels = MemoryMarshal.AsBytes(framebuffer.Pixels);
            var rowBytes = size.Width * 4;
            unsafe
            {
                for (var y = 0; y < size.Height; y++)
                {
                    pixels.Slice(y * rowBytes, rowBytes)
                        .CopyTo(new Span<byte>((byte*)target.Address + y * target.RowBytes, rowBytes));
                }
            }
        }

        InvalidateVisual();
        if (client.CanResize && !_wasResizable)
        {
            _wasResizable = true;
            RequestSize();
        }
    }

    public override void Render(DrawingContext context)
    {
        // Sin fondo, el control no recibiría el ratón fuera de la imagen.
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_bitmap is not { } bitmap)
            return;

        // La imagen mide píxeles físicos: a su tamaño real si cabe exacta, o ajustada a la ventana.
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var natural = new Size(bitmap.PixelSize.Width / scaling, bitmap.PixelSize.Height / scaling);
        var factor = Math.Min(Bounds.Width / natural.Width, Bounds.Height / natural.Height);
        if (Math.Abs(Bounds.Width - natural.Width) < 2 && Math.Abs(Bounds.Height - natural.Height) < 2)
            factor = 1;
        var size = natural * factor;
        // En píxeles enteros para que no se vea borrosa.
        var x = Math.Floor((Bounds.Width - size.Width) / 2 * scaling) / scaling;
        var y = Math.Floor((Bounds.Height - size.Height) / 2 * scaling) / scaling;
        _imageArea = new Rect(new Point(Math.Max(0, x), Math.Max(0, y)), size);
        context.DrawImage(bitmap, _imageArea);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _resizeTimer.Stop();
        if (!_ended)
            _resizeTimer.Start();
    }

    private void RequestSize()
    {
        _resizeTimer.Stop();
        // Quien solo mira no cambia la pantalla de los demás.
        if (_client is not { CanResize: true } client || _connection.ViewOnly || !IsEffectivelyVisible)
            return;
        var size = _connection.ResolutionMode == ResolutionMode.Fixed
            ? new PixelSize(_connection.FixedWidth, _connection.FixedHeight)
            : PixelSize.FromSize(Bounds.Size, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        if (size == _requestedSize || size.Width < 200 || size.Height < 200)
            return;
        _requestedSize = size;
        client.RequestSize(size.Width, size.Height);
    }

    private void ShowCursor(RfbCursor cursor)
    {
        var previous = Cursor;
        if (cursor.Pixels.Length == 0)
        {
            Cursor = new Cursor(StandardCursorType.None);
        }
        else
        {
            using var bitmap = new WriteableBitmap(new PixelSize(cursor.Width, cursor.Height), new Vector(96, 96), PixelFormats.Bgra8888, AlphaFormat.Unpremul);
            using (var target = bitmap.Lock())
            {
                var pixels = MemoryMarshal.Cast<uint, int>(cursor.Pixels).ToArray();
                for (var y = 0; y < cursor.Height; y++)
                    Marshal.Copy(pixels, y * cursor.Width, target.Address + y * target.RowBytes, cursor.Width);
            }

            Cursor = new Cursor(bitmap, new PixelPoint(cursor.HotspotX, cursor.HotspotY));
        }

        previous?.Dispose();
    }

    // ---- Ratón ----

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        SendPointer(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        SendPointer(e);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        SendPointer(e);
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        // La rueda son pulsaciones de los botones 4 a 7.
        Scroll(e.Delta.Y, 3, 4);
        Scroll(e.Delta.X, 5, 6);

        void Scroll(double delta, int positive, int negative)
        {
            if (delta == 0)
                return;
            for (var i = Math.Max(1, (int)Math.Round(Math.Abs(delta))); i > 0; i--)
            {
                SendPointer(e, (byte)(1 << (delta > 0 ? positive : negative)));
                SendPointer(e);
            }
        }
    }

    private void SendPointer(PointerEventArgs e, byte extraButtons = 0)
    {
        if (_client is not { } client || _bitmap is not { } bitmap || _connection.ViewOnly || _imageArea.Width <= 0)
            return;
        var pointer = e.GetPosition(this);
        var x = (pointer.X - _imageArea.X) / _imageArea.Width * bitmap.PixelSize.Width;
        var y = (pointer.Y - _imageArea.Y) / _imageArea.Height * bitmap.PixelSize.Height;
        var state = e.GetCurrentPoint(this).Properties;
        var buttons = (state.IsLeftButtonPressed ? 1 : 0) | (state.IsMiddleButtonPressed ? 2 : 0) | (state.IsRightButtonPressed ? 4 : 0);
        client.SendPointer(
            (int)Math.Clamp(x, 0, bitmap.PixelSize.Width - 1), (int)Math.Clamp(y, 0, bitmap.PixelSize.Height - 1), (byte)(buttons | extraButtons));
    }

    // ---- Teclado ----

    /// <summary>
    /// Aquí van las teclas especiales y los atajos. El texto se envía en <see cref="OnTextInput"/>, ya compuesto por
    /// el sistema, para que funcionen los acentos y AltGr con cualquier distribución de teclado.
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_client is null)
            return;
        if (e.Key == Key.RightAlt)
        {
            _altGr = true;
            // Windows simula AltGr como Ctrl izquierdo + Alt derecho.
            if (OperatingSystem.IsWindows() && _pressedKeys.Remove(PhysicalKey.ControlLeft))
                SendKey(VncKeys.LeftControl, false);
            e.Handled = true;
            return;
        }

        var keysym = VncKeys.FromSpecial(e.Key);
        if (keysym == 0 && !_altGr && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0)
            keysym = VncKeys.FromShortcut(e);
        if (keysym == 0)
            return;
        _pressedKeys[e.PhysicalKey] = keysym;
        SendKey(keysym, true);
        e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.RightAlt)
            _altGr = false;
        if (_pressedKeys.Remove(e.PhysicalKey, out var keysym))
            SendKey(keysym, false);
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        foreach (var rune in (e.Text ?? "").EnumerateRunes())
        {
            if (rune.Value < ' ' || rune.Value == 0x7F)
                continue;
            var keysym = VncKeys.FromCharacter(rune.Value);
            SendKey(keysym, true);
            SendKey(keysym, false);
        }

        e.Handled = true;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        // Al perder el foco no llega la suelta: Alt o Ctrl se quedarían pulsados en el equipo remoto.
        foreach (var keysym in _pressedKeys.Values)
            SendKey(keysym, false);
        _pressedKeys.Clear();
        _altGr = false;
    }

    private void SendKey(uint keysym, bool down)
    {
        if (!_connection.ViewOnly)
            _client?.SendKey(keysym, down);
    }

    // ---- Portapapeles ----

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _ = SendClipboardAsync();
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _ = SendClipboardAsync();
    }

    private void OnWindowActivated(object? sender, EventArgs e) => _ = SendClipboardAsync();

    /// <summary>El sistema no avisa de los cambios: se comprueba al volver a la sesión.</summary>
    private async Task SendClipboardAsync()
    {
        if (!_connection.ShareClipboard || _connection.ViewOnly || _client is not { } client || !IsFocused
            || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        var text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text) || text == _lastClipboard)
            return;
        _lastClipboard = text;
        client.SendClipboard(text);
    }

    private async Task ReceiveClipboardAsync(string text)
    {
        if (!_connection.ShareClipboard || _ended || text.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        _lastClipboard = text;
        await clipboard.SetTextAsync(text);
    }
}
