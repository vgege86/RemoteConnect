using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;
using RemoteConnect.Sessions;

namespace RemoteConnect.Dialogs;

/// <summary>Ejecuta un comando en uno o varios servidores SSH a la vez y muestra lo que responde cada uno.</summary>
internal sealed class RunCommandDialog : Window
{
    private const int MaxSimultaneous = 8;

    private readonly Func<ConnectionProfile, Task<(ConnectionProfile Connection, string? Password)?>> _prepare;
    private readonly SessionServices _services;
    private readonly List<(CheckBox Box, ConnectionProfile Connection)> _servers = [];
    private readonly TextBox _command = new()
    {
        AcceptsReturn = true, Height = 90, FontFamily = CommandDialog.Monospace, PlaceholderText = "Escribe un comando o elige uno guardado",
    };
    private readonly StackPanel _results = new() { Spacing = 6, Margin = new Thickness(0, 0, 14, 0) };
    private readonly Button _run = new() { Content = "Ejecutar", Classes = { "accent" } };
    private readonly Button _stop = new() { Content = "Detener", IsEnabled = false };
    private CancellationTokenSource? _running;

    public RunCommandDialog(
        List<Server> servers, Func<List<SavedCommand>> getCommands, Func<Window, Task> editCommands,
        Func<ConnectionProfile, Task<(ConnectionProfile Connection, string? Password)?>> prepare, SessionServices services)
    {
        _prepare = prepare;
        _services = services;
        Title = "Ejecutar un comando";
        Width = 960;
        Height = 680;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var saved = new ComboBox { PlaceholderText = "Comandos guardados", MinWidth = 260 };
        Fill();
        saved.SelectionChanged += (_, _) =>
        {
            if (saved.SelectedItem is ComboBoxItem { Tag: SavedCommand selected })
                _command.Text = selected.Text;
        };
        var edit = new Button { Content = "Editar los comandos…" };
        edit.Click += async (_, _) =>
        {
            await editCommands(this);
            Fill();
        };
        _run.Click += async (_, _) => await RunAsync();
        _stop.Click += (_, _) => _running?.Cancel();
        var close = new Button { Content = "Cerrar", IsCancel = true };
        close.Click += (_, _) => Close();
        Closed += (_, _) => _running?.Cancel();
        Opened += (_, _) => _command.Focus();

        var grid = new Grid { Margin = new Thickness(20), ColumnDefinitions = new("270,20,*"), RowDefinitions = new("*,Auto") };
        Add(BuildServerList(servers), 0, 0);
        Add(new DockPanel
        {
            Children =
            {
                Top(new StackPanel
                {
                    Spacing = 8, Margin = new Thickness(0, 0, 0, 12),
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { saved, edit } },
                        _command,
                        new TextBlock
                        {
                            Text = "No puede preguntar nada mientras se ejecuta: «sudo», por ejemplo, solo funciona si no pide contraseña.",
                            Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
                        },
                    },
                }),
                new ScrollViewer { Content = _results },
            },
        }, 2, 0);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _run, _stop, close },
        };
        Add(buttons, 2, 1);
        Content = grid;

        void Add(Control control, int column, int row)
        {
            Grid.SetColumn(control, column);
            Grid.SetRow(control, row);
            grid.Children.Add(control);
        }

        void Fill()
        {
            saved.ItemsSource = getCommands().ConvertAll(c => new ComboBoxItem { Content = new TextBlock { Text = c.Name }, Tag = c });
            saved.SelectedItem = null;
        }
    }

    public sealed record Server(ConnectionProfile Connection, string Category, bool IsSelected);

    private DockPanel BuildServerList(List<Server> servers)
    {
        var list = new StackPanel();
        foreach (var category in servers.GroupBy(s => s.Category))
        {
            list.Children.Add(new TextBlock { Text = category.Key, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            foreach (var server in category)
            {
                var box = new CheckBox { Content = new TextBlock { Text = server.Connection.Name }, IsChecked = server.IsSelected };
                ToolTip.SetTip(box, server.Connection.Address);
                _servers.Add((box, server.Connection));
                list.Children.Add(box);
            }
        }

        var all = new Button { Content = "Todos" };
        all.Click += (_, _) => Check(true);
        var none = new Button { Content = "Ninguno" };
        none.Click += (_, _) => Check(false);
        return new DockPanel
        {
            Children =
            {
                Top(new DockPanel
                {
                    Children =
                    {
                        Right(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { all, none } }),
                        new TextBlock { Text = "Servidores", VerticalAlignment = VerticalAlignment.Center },
                    },
                }),
                new ScrollViewer { Content = list },
            },
        };

        void Check(bool value) => _servers.ForEach(s => s.Box.IsChecked = value);
    }

    private async Task RunAsync()
    {
        var text = _command.Text?.Trim() ?? "";
        var selected = _servers.Where(s => s.Box.IsChecked == true).Select(s => s.Connection).ToList();
        if (text.Length == 0 || selected.Count == 0)
        {
            await MessageDialog.ShowAsync(this, text.Length == 0 ? "Escribe el comando." : "Marca al menos un servidor.");
            return;
        }

        if (selected.Count > 1 && !await MessageDialog.ConfirmAsync(this,
                $"¿Ejecutar esto en {selected.Count} servidores?\n\n{text}\n\nServidores: {string.Join(", ", selected.Select(c => c.Name))}", "Ejecutar"))
            return;

        using var cancellation = _running = new CancellationTokenSource();
        _run.IsEnabled = false;
        _stop.IsEnabled = true;
        _results.Children.Clear();
        var rows = selected.ConvertAll(c => new Row(c.Name));
        _results.Children.AddRange(rows.Select(r => r.View));
        try
        {
            // Las contraseñas que falten se piden de una en una y antes de empezar: cancelar la primera no deja nada a medias.
            var ready = new List<(Row Row, ConnectionProfile Connection, string? Password)>();
            for (var i = 0; i < selected.Count && !cancellation.IsCancellationRequested; i++)
            {
                if (await _prepare(selected[i]) is var (connection, password))
                    ready.Add((rows[i], connection, password));
                else
                    rows[i].Show("cancelado", Brushes.Gray, null);
            }

            using var slots = new SemaphoreSlim(MaxSimultaneous);
            await Task.WhenAll(ready.Select(async item =>
            {
                try
                {
                    await slots.WaitAsync(cancellation.Token);
                    try
                    {
                        item.Row.Show("ejecutando…", Brushes.Orange, null);
                        var result = await RemoteCommand.RunAsync(item.Connection, item.Password, text, _services, cancellation.Token);
                        var failed = result.ExitCode is not 0;
                        item.Row.Show(failed ? $"terminado con error ({result.ExitCode?.ToString() ?? "sin código"})" : "correcto",
                            failed ? Brushes.IndianRed : Brushes.LimeGreen, result.Output.Trim('\r', '\n'));
                    }
                    finally
                    {
                        slots.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    item.Row.Show("detenido", Brushes.Gray, null);
                }
                catch (SessionException ex)
                {
                    var stopped = ex.End.Message is null || cancellation.IsCancellationRequested;
                    item.Row.Show(stopped ? "cancelado" : "no se ha ejecutado", stopped ? Brushes.Gray : Brushes.IndianRed, stopped ? null
                        : ex.End.Message + (ex.End.Remedy is null ? "" : "\n\nAbre antes una consola en este servidor para confirmar que confías en él."));
                }
            }));
        }
        finally
        {
            foreach (var row in rows.Where(r => r.IsPending))
                row.Show("cancelado", Brushes.Gray, null);
            _running = null;
            _run.IsEnabled = true;
            _stop.IsEnabled = false;
        }
    }

    private static Control Top(Control control)
    {
        DockPanel.SetDock(control, Dock.Top);
        return control;
    }

    private static Control Right(Control control)
    {
        DockPanel.SetDock(control, Dock.Right);
        return control;
    }

    /// <summary>Resultado de un servidor.</summary>
    private sealed class Row
    {
        private readonly TextBlock _status = new() { Text = "en espera", Foreground = Brushes.Gray };
        private readonly SelectableTextBlock _output = new() { FontFamily = CommandDialog.Monospace, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        private readonly Border _frame;

        public Row(string name)
        {
            _frame = new Border { Child = _output, IsVisible = false, Padding = new Thickness(8), Background = new SolidColorBrush(Colors.Gray, 0.12) };
            View = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 10,
                        Children = { new TextBlock { Text = name, FontWeight = FontWeight.SemiBold }, _status },
                    },
                    _frame,
                },
            };
        }

        public Control View { get; }

        public bool IsPending { get; private set; } = true;

        public void Show(string status, IBrush brush, string? output)
        {
            IsPending = false;
            _status.Text = status;
            _status.Foreground = brush;
            _output.Text = output;
            _frame.IsVisible = !string.IsNullOrEmpty(output);
        }
    }
}
