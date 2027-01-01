using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RemoteConnect.Core;
using RemoteConnect.Platform;

namespace RemoteConnect.Dialogs;

internal sealed class OptionsDialog : Window
{
    private static readonly int[] LockMinutes = [0, 1, 5, 10, 15, 30, 60];

    public OptionsDialog(AppSettings settings, bool hasMasterPassword, BackupSettings? backup)
    {
        Title = "Opciones";
        Width = 480;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var available = LocalSystem.GetIdleTime() is not null;
        var minutes = LockMinutes.Append(settings.AutoLockMinutes).Distinct().Order().ToList();
        var lockAfter = new ComboBox
        {
            ItemsSource = minutes.ConvertAll(m => m == 0 ? "Nunca" : m == 1 ? "1 minuto" : $"{m} minutos"),
            SelectedIndex = minutes.IndexOf(settings.AutoLockMinutes),
            IsEnabled = hasMasterPassword && available,
        };
        var checkHosts = new CheckBox { Content = "Mostrar qué equipos responden", IsChecked = settings.CheckHosts };
        var logAccess = new CheckBox { Content = "Apuntar cuándo se entra en cada equipo y cuánto tiempo", IsChecked = settings.LogAccess };
        var reconnect = new CheckBox { Content = "Reconectar solas las consolas que se corten", IsChecked = settings.ReconnectConsoles };
        var editor = new TextBox { Text = settings.Editor, PlaceholderText = OperatingSystem.IsWindows() ? "Bloc de notas" : "El editor de texto del sistema" };
        var chooseEditor = new Button { Content = "Elegir…", Margin = new Thickness(8, 0, 0, 0) };
        chooseEditor.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Programa para editar" });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
                editor.Text = path;
        };
        DockPanel.SetDock(chooseEditor, Dock.Right);

        var backUp = new CheckBox { Content = "Guardar una copia cifrada cada vez que cambie algo", IsChecked = backup is not null };
        var folder = new TextBox { Text = backup?.Folder, PlaceholderText = "Carpeta: otro disco, la red, OneDrive…" };
        var choose = new Button { Content = "Elegir…", Margin = new Thickness(8, 0, 0, 0) };
        choose.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Carpeta de las copias" });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
                folder.Text = path;
        };
        DockPanel.SetDock(choose, Dock.Right);
        var hasPassword = backup?.ProtectedPassword is not null;
        var password = new TextBox { PasswordChar = '●', PlaceholderText = hasPassword ? "Contraseña: sin cambios" : "Contraseña de la copia" };
        var repeat = new TextBox { PasswordChar = '●', PlaceholderText = "Repetir la contraseña" };
        var backupPanel = new StackPanel
        {
            Spacing = 8, IsVisible = backup is not null,
            Children =
            {
                new DockPanel { Children = { choose, folder } }, password, repeat,
                Note("Incluye conexiones, credenciales y comandos. Se recupera con «Importar…» y esta contraseña; si la olvidas, la copia no sirve. "
                    + "Se conservan las 10 últimas y una por día de los 30 últimos días con cambios."),
            },
        };
        backUp.IsCheckedChanged += (_, _) => backupPanel.IsVisible = backUp.IsChecked == true;
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(20, 8, 20, 0) };

        var master = new Button { Content = hasMasterPassword ? "Cambiar la contraseña maestra…" : "Poner contraseña maestra…" };
        master.Click += (_, _) => Accept(true);
        var accept = new Button { Content = "Guardar", IsDefault = true };
        accept.Click += (_, _) => Accept(false);
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(20, 12), HorizontalAlignment = HorizontalAlignment.Right,
            Children = { accept, cancel },
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(error, Dock.Bottom);
        MaxHeight = 820;
        var options = new StackPanel
        {
            Margin = new Thickness(20, 20, 20, 0),
            Spacing = 8,
            Children =
            {
                Heading("Seguridad"),
                master,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 6, 0, 0),
                    Children = { new TextBlock { Text = "Bloquear si no se usa el equipo en", VerticalAlignment = VerticalAlignment.Center }, lockAfter },
                },
                Note(!hasMasterPassword ? "El bloqueo necesita una contraseña maestra."
                    : !available ? "No se puede saber cuándo se usa el equipo; en Linux hace falta la biblioteca libXss."
                    : "Las sesiones abiertas no se cortan. Lo que estuvieras escribiendo en un diálogo se descarta."),
                Heading("Lista de conexiones"),
                checkHosts,
                Note("RDP y las web se comprueban en su puerto; SSH y VNC, con un ping. Lo que está tras un túnel o una puerta de enlace no se comprueba. F5 en la lista lo actualiza."),
                logAccess,
                Heading("SSH"),
                reconnect,
                new TextBlock { Text = "Editar los ficheros de los servidores con" },
                new DockPanel { Children = { chooseEditor, editor } },
                Heading("Copia de seguridad"),
                backUp,
                backupPanel,
            },
        };
        Content = new DockPanel { Children = { buttons, error, new ScrollViewer { Content = options } } };
        Opened += (_, _) => accept.Focus();

        void Accept(bool changeMasterPassword)
        {
            var enabled = backUp.IsChecked == true;
            error.Text = !enabled ? null
                : string.IsNullOrWhiteSpace(folder.Text) ? "Elige la carpeta de las copias."
                : !Path.IsPathFullyQualified(folder.Text.Trim()) ? "Escribe la ruta completa de la carpeta."
                : (password.Text ?? "") != (repeat.Text ?? "") ? "Las contraseñas de la copia no coinciden."
                : string.IsNullOrEmpty(password.Text) && !hasPassword ? "Escribe una contraseña para la copia."
                : null;
            error.IsVisible = error.Text is not null;
            if (error.Text is null)
            {
                Close(new Result(Read(),
                    enabled ? new BackupChoice(folder.Text!.Trim(), string.IsNullOrEmpty(password.Text) ? null : password.Text) : null,
                    changeMasterPassword));
            }
        }

        AppSettings Read() => settings with
        {
            AutoLockMinutes = minutes[lockAfter.SelectedIndex], CheckHosts = checkHosts.IsChecked == true,
            LogAccess = logAccess.IsChecked == true, ReconnectConsoles = reconnect.IsChecked == true, Editor = editor.Text?.Trim().Trim('"') ?? "",
        };

        static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };

        static TextBlock Note(string text) => new() { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    }

    /// <param name="NewPassword"><c>null</c> para conservar la que hay.</param>
    public sealed record BackupChoice(string Folder, string? NewPassword);

    /// <param name="Backup"><c>null</c> para no hacer copias.</param>
    public sealed record Result(AppSettings Settings, BackupChoice? Backup, bool ChangeMasterPassword);
}
