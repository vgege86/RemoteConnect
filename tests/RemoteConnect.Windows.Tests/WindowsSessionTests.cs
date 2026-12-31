using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Platform;
using RemoteConnect.Sessions;

namespace RemoteConnect.Windows.Tests;

/// <summary>
/// Usa el control de Escritorio remoto de verdad. La prueba contra un servidor necesita REMOTECONNECT_TEST_HOST,
/// REMOTECONNECT_TEST_USER y REMOTECONNECT_TEST_PASSWORD; sin ellas solo se prueba un equipo inaccesible.
/// </summary>
public class WindowsSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void Dpapi_round_trips()
    {
        var protector = LocalSystem.CreateProtector("");
        Assert.Equal("contraseña ñ", protector.Unprotect(protector.Protect("contraseña ñ")));
        Assert.Null(protector.Unprotect("AAAA"));
    }

    [Fact]
    public void Sessions_connect_resize_and_report_errors() => RunOnUiThread(async () =>
    {
        var unreachable = new ConnectionProfile { Name = "cerrado", Host = "127.0.0.1", Port = 1, UserName = "x" };
        var (_, _, ended, _) = Open(unreachable, "x");
        var end = await ended.WaitAsync(Timeout);
        Assert.False(string.IsNullOrWhiteSpace(end.Message));

        if (Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_HOST") is not { Length: > 0 } host)
            return;

        var profile = new ConnectionProfile
        {
            Name = "real", Host = host, VerifyServer = false, DriveSharing = DriveSharing.Selected, SharedFolders = [@"C:\"],
            UserName = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_USER")!,
        };
        var (window, connected, realEnded, connections) = Open(profile, Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_PASSWORD")!);
        var first = await Task.WhenAny(connected, realEnded).WaitAsync(Timeout);
        Assert.True(first == connected, realEnded.IsCompleted ? realEnded.Result.Message ?? "terminó sin mensaje" : "");

        // Empieza a cambiar mientras el servidor aún inicia la sesión, que es cuando lo rechaza.
        const int changes = 5;
        for (var i = 0; i < changes; i++)
        {
            window.Width = i % 2 == 0 ? 1100 : 900;
            window.Height = i % 2 == 0 ? 800 : 600;
            await Task.WhenAny(realEnded, Task.Delay(TimeSpan.FromSeconds(i == changes - 1 ? 35 : 5)));
            Assert.False(realEnded.IsCompleted, $"Se cerró en el cambio {i}: {(realEnded.IsCompleted ? realEnded.Result.Message ?? "sin mensaje" : "")}");
        }

        // Más de 30 s después del último cambio: si el servidor no lo hubiera aceptado, se habría reconectado.
        Assert.Equal(1, connections());
        window.Close();
    });

    private static (Window Window, Task Connected, Task<SessionEnd> Ended, Func<int> Connections) Open(ConnectionProfile profile, string password)
    {
        var connected = new TaskCompletionSource();
        var ended = new TaskCompletionSource<SessionEnd>();
        var session = LocalSystem.CreateRdpSession(profile, password);
        var connections = 0;
        session.Connected += () =>
        {
            connections++;
            connected.TrySetResult();
        };
        session.Ended += e => ended.TrySetResult(e);
        var window = new Window { Width = 900, Height = 600, Content = session };
        window.Show();
        return (window, connected.Task, ended.Task, () => connections);
    }

    private static void RunOnUiThread(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Program.BuildAvaloniaApp().SetupWithoutStarting();
            using var done = new CancellationTokenSource();
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                done.Cancel();
            });
            Dispatcher.UIThread.MainLoop(done.Token);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
