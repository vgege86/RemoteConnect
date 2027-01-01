using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RemoteConnect.Core;

namespace RemoteConnect.Sessions;

/// <summary>Sesión con <c>xfreerdp3</c>, que dibuja dentro de nuestra ventana.</summary>
internal sealed partial class FreeRdpSession : RdpSession
{
    private const string Executable = "xfreerdp3";
    private const string AlternativeExecutable = "xfreerdp";

    /// <summary>
    /// FreeRDP solo escribe esto en el registro de errores cuando el certificado no es el que recordaba. La pregunta
    /// que hace después por la salida estándar no sirve: se queda en su búfer.
    /// </summary>
    private const string CertificateChangedMark = "NEW HOST IDENTIFICATION";

    private const int SigTerm = 15;

    /// <summary>Código de salida cuando la conexión se corta a mitad de una renegociación.</summary>
    private const int ExitConnectCancelled = 145;

    /// <summary>Un corte en este plazo tras cambiar la resolución se atribuye al cambio.</summary>
    private static readonly TimeSpan ResizeGrace = TimeSpan.FromSeconds(10);

    private readonly ConnectionProfile _connection;
    private readonly string _password;
    private readonly GatewayAccount? _gateway;
    private readonly DispatcherTimer _timer;
    private X11? _x11;
    private Process? _process;
    private nint _host;
    private nint _child;
    private (int Width, int Height) _lastSize;
    private bool _certificateChanged;
    private bool _wasConnected;
    private long? _resizedAt;

    public FreeRdpSession(ConnectionProfile connection, string password, GatewayAccount? gateway)
    {
        _connection = connection;
        _password = password;
        _gateway = gateway;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal, OnTick);
        _timer.Stop();
    }

    public override void FocusRemote()
    {
        if (_child == 0)
            return;
        _x11?.SetShield(_host, false);
        _x11?.Focus(_child);
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        _host = handle.Handle;
        _x11 = new X11();
        _timer.Start();
        return handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        Disconnect();
        _x11?.Dispose();
        _x11 = null;
        base.DestroyNativeControlCore(control);
    }

    /// <summary>
    /// Espera a tener tamaño para conectar, detecta la ventana de FreeRDP y la mantiene al tamaño de la nuestra.
    /// </summary>
    private void OnTick(object? sender, EventArgs e)
    {
        if (_x11 is null || HasEnded)
            return;

        var visible = IsEffectivelyVisible;
        var size = visible ? _x11.GetSize(_host) : GetExpectedSize();
        // Mientras se arrastra el borde cambia en cada tick: se espera a que se estabilice.
        var stable = size == _lastSize;
        _lastSize = size;
        if (!stable || size.Width < 200 || size.Height < 200)
            return;

        if (_process is null)
        {
            Start(size);
            return;
        }

        var child = _x11.FindChild(_host);
        if (child == 0)
            return;
        if (visible && _x11.GetSize(child) != size)
        {
            _x11.Resize(child, size.Width, size.Height);
            _resizedAt = Stopwatch.GetTimestamp();
        }

        if (_child != child)
        {
            _child = child;
            if (this.CanTakeFocus())
                FocusRemote();
            if (!_wasConnected)
                RaiseConnected();
            _wasConnected = true;
        }

        // Con la pantalla dividida, solo recibe el teclado la parte que se está usando.
        _x11.SetShield(_host, this.FindAncestorOfType<SessionView>() is { ShowsHeader: true, IsActive: false });
    }

    private void Start((int Width, int Height) size)
    {
        try
        {
            var scale = (int)Math.Round((TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * 100);
            var arguments = FreeRdp.BuildArguments(_connection, _password, _gateway, _host, size.Width, size.Height, scale);
            var process = Launch(Executable) ?? Launch(AlternativeExecutable);
            if (process is null)
            {
                RaiseEnded(new SessionEnd("Falta FreeRDP 3. Instálalo con tu gestor de paquetes; en Debian y Ubuntu:\n\nsudo apt install freerdp3-x11"));
                return;
            }

            _process = process;
            // Si el sistema cierra la aplicación, FreeRDP no debe quedarse conectado sin ventana.
            EventHandler onProcessExit = (_, _) => Terminate(process);
            AppDomain.CurrentDomain.ProcessExit += onProcessExit;
            process.Exited += (_, _) => AppDomain.CurrentDomain.ProcessExit -= onProcessExit;
            process.EnableRaisingEvents = true;
            process.ErrorDataReceived += OnError;
            process.BeginErrorReadLine();
            // Hay que leerla aunque no interese, o FreeRDP se bloquearía al llenarse.
            process.BeginOutputReadLine();
            using (process.StandardInput)
            {
                foreach (var argument in arguments)
                    process.StandardInput.Write(argument + "\n");
            }

            _ = WaitForExitAsync(process);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            RaiseEnded(new SessionEnd($"No se ha podido conectar: {ex.Message}"));
        }
    }

    private static Process? Launch(string executable)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(executable, "/args-from:stdin")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private async Task WaitForExitAsync(Process process)
    {
        await process.WaitForExitAsync();
        if (process.ExitCode == ExitConnectCancelled && _x11 is not null
            && _resizedAt is { } resizedAt && Stopwatch.GetElapsedTime(resizedAt) < ResizeGrace)
        {
            // Algunos servidores (xrdp) cortan si el cambio de resolución coincide con un refresco de pantalla.
            // El siguiente tick vuelve a conectar, ya con el tamaño nuevo.
            _resizedAt = null;
            _child = 0;
            _process = null;
            return;
        }

        RaiseEnded(Describe(process.ExitCode));
    }

    private SessionEnd Describe(int exitCode)
    {
        if (!_certificateChanged)
            return new SessionEnd(FreeRdp.DescribeExit(exitCode), Unreachable: !_wasConnected && FreeRdp.IsUnreachable(exitCode));

        var config = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return new SessionEnd(
            "El certificado del servidor ha cambiado desde la última conexión. Es normal si se ha renovado o se ha "
            + "reinstalado el equipo, pero también podría ser alguien haciéndose pasar por él.",
            new SessionRemedy("Confiar en el nuevo certificado",
                () => File.Delete(FreeRdp.KnownCertificatePath(config, _connection))));
    }

    private void OnError(object sender, DataReceivedEventArgs e)
    {
        Debug.WriteLineIf(e.Data is not null, e.Data);
        // Llegado aquí, FreeRDP pregunta por consola y se quedaría esperando para siempre.
        if (e.Data?.Contains(CertificateChangedMark, StringComparison.Ordinal) != true)
            return;
        _certificateChanged = true;
        Terminate((Process)sender);
    }

    public override void Disconnect()
    {
        _timer.Stop();
        if (_process is not { HasExited: false } process)
            return;
        Terminate(process);
        // Por si no atiende la petición de cierre.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            if (!process.HasExited)
                process.Kill();
        });
    }

    /// <summary>Cierre ordenado: FreeRDP desmonta sus recursos compartidos y se despide del servidor.</summary>
    private static void Terminate(Process process)
    {
        if (!process.HasExited)
            _ = Kill(process.Id, SigTerm);
    }

    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int Kill(int pid, int signal);
}
