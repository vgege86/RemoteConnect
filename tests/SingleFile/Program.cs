using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Platform;
using RemoteConnect.Sessions;

internal static class Check
{
    [STAThread]
    private static int Main()
    {
        RemoteConnect.Program.BuildAvaloniaApp().SetupWithoutStarting();
        return Dispatcher.UIThread.InvokeAsync(RunAsync) is var task && Loop(task) ? task.Result : 9;
    }

    private static bool Loop(Task<int> task)
    {
        var stop = new CancellationTokenSource();
        task.ContinueWith(_ => stop.Cancel());
        Dispatcher.UIThread.MainLoop(stop.Token);
        Console.WriteLine($"estado: {task.Status} {task.Exception}");
        return task.IsCompletedSuccessfully;
    }

    private static async Task<int> RunAsync()
    {
        var real = new ConnectionProfile
        {
            Name = "real", Host = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_HOST")!, VerifyServer = false,
            UserName = Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_USER")!,
        };
        var ok = true;
        foreach (var profile in (ConnectionProfile[])[real, real with { Host = "127.0.0.1", Port = 1, GatewayHost = "127.0.0.1", GatewayPort = 1 }, real])
        {
            var session = LocalSystem.CreateRdpSession(profile, Environment.GetEnvironmentVariable("REMOTECONNECT_TEST_PASSWORD")!,
                profile.UsesGateway ? new GatewayAccount("x", "x") : null);
            var done = new TaskCompletionSource<string>();
            session.Connected += () => done.TrySetResult("conectada");
            session.Ended += e => done.TrySetResult("fin: " + e.Message);
            var window = new Window { Width = 900, Height = 600, Content = session };
            window.Show();
            var result = await done.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await Task.Delay(3000);
            Console.WriteLine($"{(profile.UsesGateway ? "puerta" : "real")}: {result}");
            ok &= profile.UsesGateway ? !result.Contains("No se ha podido iniciar") : result == "conectada";
            window.Close();
        }

        foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
        {
            if (module.FileName.Contains("rdp", StringComparison.OrdinalIgnoreCase) || module.FileName.Contains("mstsc", StringComparison.OrdinalIgnoreCase))
                Console.WriteLine(module.FileName);
        }

        return ok ? 0 : 1;
    }
}
