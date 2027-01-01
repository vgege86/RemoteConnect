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
            desktop.MainWindow = CreateMainWindow(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    private Window CreateMainWindow(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var (folder, portable) = DataFolder.Find(
            Path.GetDirectoryName(Environment.ProcessPath),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify));
        var storePath = Path.Combine(folder, "connections.json");
        try
        {
            Directory.CreateDirectory(folder);
            if (!TryLockInstance(Path.Combine(folder, "lock")))
                return MessageDialog.Standalone("RemoteConnect ya está abierto.");

            var store = ConnectionStore.Load(storePath);
            var vault = new SecretVault(store, portable ? null : LocalSystem.CreateProtector(folder));
            var hostKeys = new HostKeyStore(Path.Combine(folder, "known_hosts.json"));
            var recent = new RecentConnections(Path.Combine(folder, "recent.json"));
            if (!vault.IsLocked)
                return CreateWindow();

            var unlock = new UnlockWindow(vault);
            unlock.Unlocked += () =>
            {
                desktop.MainWindow = CreateWindow();
                desktop.MainWindow.Show();
                unlock.Close();
            };
            return unlock;

            MainWindow CreateWindow()
            {
                var window = new MainWindow(store, vault, hostKeys, recent, Path.Combine(folder, "settings.json"));
                _ = window.CheckForUpdatesAsync();
                return window;
            }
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
