using System.Runtime.InteropServices;
using Avalonia;

namespace RemoteConnect;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Desde .NET 10 estas señales matan el proceso sin más; Exit lanza ProcessExit, que cierra las sesiones.
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => Environment.Exit(0));
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => Environment.Exit(0));
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
