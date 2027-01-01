using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;
using RemoteConnect.Platform;

namespace RemoteConnect.Dialogs;

internal sealed class OptionsDialog : Window
{
    private static readonly int[] LockMinutes = [0, 1, 5, 10, 15, 30, 60];

    public OptionsDialog(AppSettings settings, bool hasMasterPassword)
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

        var master = new Button { Content = hasMasterPassword ? "Cambiar la contraseña maestra…" : "Poner contraseña maestra…" };
        master.Click += (_, _) => Close(new Result(Read(), true));
        var accept = new Button { Content = "Guardar", IsDefault = true };
        accept.Click += (_, _) => Close(new Result(Read(), false));
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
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
                Note("RDP se comprueba en su puerto; SSH y VNC, con un ping. Lo que está tras un túnel no se comprueba. F5 en la lista lo actualiza."),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel },
                },
            },
        };
        Opened += (_, _) => accept.Focus();

        AppSettings Read() => settings with { AutoLockMinutes = minutes[lockAfter.SelectedIndex], CheckHosts = checkHosts.IsChecked == true };

        static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };

        static TextBlock Note(string text) => new() { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    }

    public sealed record Result(AppSettings Settings, bool ChangeMasterPassword);
}
