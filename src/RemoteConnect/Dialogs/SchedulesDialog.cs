using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;
using RemoteConnect.Sessions;

namespace RemoteConnect.Dialogs;

/// <summary>Comandos programados y su último resultado en cada servidor.</summary>
internal sealed class SchedulesDialog : Window
{
    private readonly List<ScheduledCommand> _schedules;
    private readonly List<Server> _servers;
    private readonly ScheduleRunner _runner;
    private readonly ListBox _list = new();
    private readonly StackPanel _results = new() { Spacing = 10, Margin = new Thickness(0, 0, 14, 0) };
    private bool _refreshing;

    /// <param name="schedules">Se modifica directamente.</param>
    /// <param name="save">Guarda los cambios en disco.</param>
    public SchedulesDialog(List<ScheduledCommand> schedules, List<Server> servers, ScheduleRunner runner, Func<Task> save)
    {
        _schedules = schedules;
        _servers = servers;
        _runner = runner;
        Title = "Comandos programados";
        Width = 940;
        Height = 620;
        MinWidth = 720;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var create = new Button { Content = "Nuevo…" };
        var change = new Button { Content = "Editar…" };
        var run = new Button { Content = "Comprobar ahora" };
        var remove = new Button { Content = "Eliminar" };
        create.Click += async (_, _) => await EditAsync(new ScheduledCommand());
        change.Click += async (_, _) => await EditSelectedAsync();
        run.Click += (_, _) => _runner.RunNow(Selected!);
        remove.Click += async (_, _) =>
        {
            if (Selected is not { } selected || !await MessageDialog.ConfirmAsync(this, $"¿Eliminar «{selected.Name}»?", "Eliminar"))
                return;
            _schedules.Remove(selected);
            _runner.Reset(selected.Id);
            await save();
            Refresh(null);
        };
        var close = new Button { Content = "Cerrar", IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);

        _list.SelectionChanged += (_, _) =>
        {
            if (_refreshing)
                return;
            change.IsEnabled = remove.IsEnabled = run.IsEnabled = Selected is not null;
            ShowResults();
        };
        _list.DoubleTapped += async (_, _) => await EditSelectedAsync();
        _runner.Changed += OnChanged;
        Closed += (_, _) => _runner.Changed -= OnChanged;
        Opened += (_, _) => _list.Focus();

        var note = new TextBlock
        {
            Text = "Se lanzan cada cierto tiempo mientras RemoteConnect esté abierto, y avisan cuando el comando empieza a fallar: cuando termina con un código "
                + "distinto de 0. Solo usan contraseñas guardadas.",
            TextWrapping = TextWrapping.Wrap,
        };
        var panes = new Grid { ColumnDefinitions = new("330,20,*"), Children = { _list, new ScrollViewer { Content = _results } } };
        Grid.SetColumn(panes.Children[1], 2);
        var buttons = new DockPanel
        {
            LastChildFill = false,
            Children = { close, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { create, change, run, remove } } },
        };
        var grid = new Grid { Margin = new Thickness(20), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 12, Children = { note, panes, buttons } };
        Grid.SetRow(panes, 1);
        Grid.SetRow(buttons, 2);
        Content = grid;
        // Al abrirlo por un aviso, lo que interesa es lo que falla.
        Refresh((_schedules.Find(IsFailing) ?? _schedules.FirstOrDefault())?.Id);
        change.IsEnabled = remove.IsEnabled = run.IsEnabled = Selected is not null;

        async Task EditSelectedAsync()
        {
            if (Selected is { } selected)
                await EditAsync(selected);
        }

        async Task EditAsync(ScheduledCommand schedule)
        {
            if (_servers.Count == 0)
            {
                await MessageDialog.ShowAsync(this, "No hay ninguna conexión SSH en la que lanzar comandos.");
                return;
            }

            if (await new ScheduleDialog(schedule, _servers).ShowDialog<ScheduledCommand?>(this) is not { } result)
                return;
            var index = _schedules.FindIndex(s => s.Id == result.Id);
            if (index >= 0)
                _schedules[index] = result;
            else
                _schedules.Add(result);
            _runner.Reset(result.Id);
            await save();
            Refresh(result.Id);
            change.IsEnabled = remove.IsEnabled = run.IsEnabled = true;
            _runner.Tick();
        }
    }

    public sealed record Server(Guid Id, string Name, string Category);

    private ScheduledCommand? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as ScheduledCommand;

    private bool IsFailing(ScheduledCommand schedule) => Statuses(schedule).Any(s => s.Status?.Failed == true);

    private IEnumerable<(Server Server, ScheduleStatus? Status)> Statuses(ScheduledCommand schedule) =>
        _servers.Where(s => schedule.Servers.Contains(s.Id)).Select(s => (s, _runner.GetStatus(schedule.Id, s.Id)));

    private void OnChanged() => Refresh(Selected?.Id);

    private void Refresh(Guid? select)
    {
        _refreshing = true;
        var items = _schedules.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s =>
        {
            var statuses = Statuses(s).ToList();
            var failing = statuses.Count(x => x.Status?.Failed == true);
            var name = new TextBlock { Text = s.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            if (failing > 0)
                name.Foreground = Brushes.IndianRed;
            return new ListBoxItem
            {
                Tag = s,
                Content = new StackPanel
                {
                    Children =
                    {
                        name,
                        new TextBlock
                        {
                            Text = $"{ScheduleDialog.Describe(s.Interval)} · servidores: {statuses.Count}"
                                + (!s.Enabled ? " · desactivado" : failing > 0 ? $" · con fallo: {failing}" : ""),
                            FontSize = 11, Opacity = 0.7,
                        },
                    },
                },
            };
        }).ToList();
        _list.ItemsSource = items;
        _list.SelectedItem = items.Find(i => ((ScheduledCommand)i.Tag!).Id == select);
        _refreshing = false;
        ShowResults();
    }

    private void ShowResults()
    {
        _results.Children.Clear();
        if (Selected is not { } selected)
        {
            _results.Children.Add(new TextBlock
            {
                Text = _schedules.Count == 0 ? "Crea el primero con «Nuevo…»: hay ejemplos preparados." : "Elige uno para ver su último resultado.", Opacity = 0.7,
            });
            return;
        }

        foreach (var (server, status) in Statuses(selected))
        {
            var (text, brush) = status switch
            {
                { IsRunning: true } => ("comprobando…", Brushes.Orange),
                { LastRun: null } or null => (selected.Enabled ? "pendiente" : "sin comprobar", Brushes.Gray),
                { IsRetrying: true } => ("sin conexión; se repite en un minuto", Brushes.Orange),
                { Failed: true } => (status.Paused ? "falla; en pausa hasta «Comprobar ahora»" : "falla", Brushes.IndianRed),
                _ => ("correcto", (IBrush)Brushes.LimeGreen),
            };
            var panel = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        Children =
                        {
                            new TextBlock { Text = server.Name, FontWeight = FontWeight.SemiBold },
                            new TextBlock { Text = text, Foreground = brush },
                            new TextBlock { Text = status?.LastRun?.ToString("g"), Opacity = 0.7 },
                        },
                    },
                },
            };
            if (status?.Message is { Length: > 0 } message)
            {
                panel.Children.Add(new Border
                {
                    Padding = new Thickness(8), Background = new SolidColorBrush(Colors.Gray, 0.12),
                    Child = new SelectableTextBlock { Text = message, FontFamily = CommandDialog.Monospace, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                });
            }

            _results.Children.Add(panel);
        }
    }
}

/// <summary>Crea o edita un comando programado.</summary>
internal sealed class ScheduleDialog : Window
{
    private static readonly (string Name, int Minutes)[] Units = [("minutos", 1), ("horas", 60), ("días", 24 * 60)];

    private static readonly (string Name, string Text)[] Examples =
    [
        ("Disco casi lleno", "df -P -x tmpfs -x devtmpfs -x squashfs -x overlay |\n  awk 'NR > 1 && $5 + 0 > 90 { print $6 \" está al \" $5; mal = 1 } END { exit mal + 0 }'"),
        ("Servicio parado", "systemctl is-active nginx"),
        ("Copia de seguridad antigua", "find /var/backups -type f -mtime -1 | grep -q . || { echo 'No hay copias de hoy'; exit 1; }"),
        ("Reinicio pendiente", "if [ -f /var/run/reboot-required ]; then echo 'Hay que reiniciar'; exit 1; fi"),
    ];

    public ScheduleDialog(ScheduledCommand schedule, List<SchedulesDialog.Server> servers)
    {
        Title = "Comando programado";
        Width = 600;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var name = new TextBox { Text = schedule.Name, PlaceholderText = "Disco casi lleno" };
        var text = new TextBox { Text = schedule.Text, AcceptsReturn = true, Height = 110, FontFamily = CommandDialog.Monospace, TextWrapping = TextWrapping.Wrap };
        var examples = new Button { Content = "Ejemplos" };
        var menu = new MenuFlyout();
        foreach (var (title, command) in Examples)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) =>
            {
                text.Text = command;
                if (string.IsNullOrWhiteSpace(name.Text) || Array.Exists(Examples, x => x.Name == name.Text))
                    name.Text = title;
            };
            menu.Items.Add(item);
        }

        examples.Flyout = menu;
        DockPanel.SetDock(examples, Dock.Right);

        var unit = Array.FindLastIndex(Units, u => schedule.Interval % u.Minutes == 0);
        var every = new NumericUpDown { Value = schedule.Interval / Units[unit].Minutes, Minimum = 1, Maximum = 10_000, FormatString = "0", Width = 120 };
        var units = new ComboBox { ItemsSource = Units.Select(u => u.Name).ToList(), SelectedIndex = unit, Width = 120 };
        var enabled = new CheckBox { Content = "Activado", IsChecked = schedule.Enabled };

        var boxes = new List<(CheckBox Box, Guid Id)>();
        var list = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        foreach (var category in servers.GroupBy(s => s.Category))
        {
            list.Children.Add(new TextBlock { Text = category.Key, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
            foreach (var server in category)
            {
                var box = new CheckBox { Content = new TextBlock { Text = server.Name }, IsChecked = schedule.Servers.Contains(server.Id) };
                boxes.Add((box, server.Id));
                list.Children.Add(box);
            }
        }

        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var accept = new Button { Content = "Guardar", IsDefault = true };
        accept.Click += (_, _) =>
        {
            var result = schedule with
            {
                Name = name.Text?.Trim() ?? "", Text = text.Text?.Trim() ?? "", Enabled = enabled.IsChecked == true,
                Interval = (int)(every.Value ?? 0) * Units[units.SelectedIndex].Minutes,
                Servers = [.. boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Id)],
            };
            error.Text = result.Validate();
            error.IsVisible = error.Text is not null;
            if (error.Text is null)
                Close(result);
        };
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        Opened += (_, _) => name.Focus();
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Nombre" }, name,
                new DockPanel
                {
                    Margin = new Thickness(0, 6, 0, 0),
                    Children = { examples, new TextBlock { Text = "Comando", VerticalAlignment = VerticalAlignment.Bottom } },
                },
                text,
                new TextBlock
                {
                    Text = "Avisa si termina con un código distinto de 0. No puede preguntar nada y se corta a los 2 minutos. No va cifrado: no pongas contraseñas.",
                    Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0),
                    Children = { new TextBlock { Text = "Cada", VerticalAlignment = VerticalAlignment.Center }, every, units, enabled },
                },
                new TextBlock { Text = "Servidores", Margin = new Thickness(0, 6, 0, 0) },
                new Border
                {
                    BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 4),
                    Child = new ScrollViewer { Content = list, MaxHeight = 200 },
                },
                error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel },
                },
            },
        };
    }

    public static string Describe(int minutes)
    {
        var (name, size) = Units.Last(u => minutes % u.Minutes == 0);
        return minutes == size ? $"cada {name switch { "minutos" => "minuto", "horas" => "hora", _ => "día" }}" : $"cada {minutes / size} {name}";
    }
}
