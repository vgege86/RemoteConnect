using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;
using RemoteConnect.Platform;

namespace RemoteConnect;

public sealed class App : Application
{
    private FileStream? _instanceLock;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => LocalSystem.TakeKeyboardFocus(window));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = CreateMainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    private Window CreateMainWindow()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
            "RemoteConnect");
        var storePath = Path.Combine(folder, "connections.json");
        try
        {
            Directory.CreateDirectory(folder);
            if (!TryLockInstance(Path.Combine(folder, "lock")))
                return MessageDialog.Standalone("RemoteConnect ya está abierto.");

            return new MainWindow(ConnectionStore.Load(storePath), LocalSystem.CreateProtector(folder),
                new HostKeyStore(Path.Combine(folder, "known_hosts.json")));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // No se toca nada: el usuario puede recuperar el fichero o su copia.
            return MessageDialog.Standalone(
                $"No se han podido abrir tus conexiones.\n\n{ex.Message}\n\nFichero: {storePath}\n"
                + $"Copia anterior: {ConnectionStore.BackupPath(storePath)}");
        }
    }

    /// <summary>Dos ventanas a la vez se pisarían los cambios al guardar.</summary>
    private bool TryLockInstance(string path)
    {
        try
        {
            _instanceLock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
    }
}
