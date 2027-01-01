using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RemoteConnect.Core;

namespace RemoteConnect.Dialogs;

/// <summary>Cuándo y cuánto tiempo se ha entrado en cada equipo.</summary>
internal sealed class AccessLogDialog : Window
{
    private const string AllClients = "Todos los clientes";
    private const string Columns = "150,110,160,*,80";

    private static readonly string[] Periods = ["Hoy", "Últimos 7 días", "Este mes", "Mes anterior", "Este año", "Todo"];
    private static readonly string[] Views = ["Cada acceso", "Total por cliente", "Total por conexión"];

    private readonly AccessLog _log;
    private readonly ComboBox _client = new() { MinWidth = 190 };
    private readonly ComboBox _period = new() { ItemsSource = Periods, SelectedIndex = 2, MinWidth = 140 };
    private readonly ComboBox _view = new() { ItemsSource = Views, SelectedIndex = 0, MinWidth = 160 };
    private readonly Border _header = new() { Padding = new Thickness(12, 4) };
    private readonly ListBox _list = new();
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private List<Access> _all = [];
    private List<Access> _shown = [];

    /// <param name="enabled">Se están apuntando los accesos nuevos.</param>
    public AccessLogDialog(AccessLog log, bool enabled)
    {
        _log = log;
        Title = "Registro de accesos";
        Width = 860;
        Height = 620;
        MinWidth = 720;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _list.ItemTemplate = new FuncDataTemplate<string[]>((cells, _) => Row(cells ?? []));

        var export = new Button { Content = "Exportar a Excel…" };
        export.Click += async (_, _) => await ExportAsync();
        var clear = new Button { Content = "Borrar el registro…" };
        clear.Click += async (_, _) => await ClearAsync();
        var close = new Button { Content = "Cerrar", IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _client, _period, _view } };
        var bottom = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                _summary,
                new TextBlock
                {
                    Text = "Se guarda sin cifrar y solo en este equipo." + (enabled ? "" : " Ahora no se apunta nada: está desactivado en «Opciones…»."),
                    Opacity = 0.7,
                },
                new DockPanel
                {
                    LastChildFill = false,
                    Children = { close, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { export, clear } } },
                },
            },
        };
        var grid = new Grid { Margin = new Thickness(20), RowDefinitions = new("Auto,Auto,*,Auto"), RowSpacing = 10, Children = { top, _header, _list, bottom } };
        Grid.SetRow(_header, 1);
        Grid.SetRow(_list, 2);
        Grid.SetRow(bottom, 3);
        Content = grid;

        Load();
        _client.SelectionChanged += (_, _) => Refresh();
        _period.SelectionChanged += (_, _) => Refresh();
        _view.SelectionChanged += (_, _) => Refresh();
        Opened += (_, _) => close.Focus();
    }

    private void Load()
    {
        string? problem = _log.Problem;
        try
        {
            _all = _log.Read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
        }

        _client.ItemsSource = new[] { AllClients }.Concat(_all.Select(a => a.Category).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)).ToList();
        _client.SelectedIndex = 0;
        Refresh();
        if (problem is not null)
            _summary.Text += $"\nNo se ha podido usar el fichero del registro: {problem}";
    }

    private void Refresh()
    {
        var today = DateTime.Today;
        var month = new DateTime(today.Year, today.Month, 1);
        var (from, to) = _period.SelectedIndex switch
        {
            0 => (today, DateTime.MaxValue),
            1 => (today.AddDays(-6), DateTime.MaxValue),
            2 => (month, DateTime.MaxValue),
            3 => (month.AddMonths(-1), month),
            4 => (new DateTime(today.Year, 1, 1), DateTime.MaxValue),
            _ => (DateTime.MinValue, DateTime.MaxValue),
        };
        var client = _client.SelectedIndex > 0 ? _client.SelectedItem as string : null;
        _shown = _all.FindAll(a => a.Start.LocalDateTime >= from && a.Start.LocalDateTime < to && (client is null || a.Category == client));

        string[] header;
        List<string[]> rows;
        if (_view.SelectedIndex == 0)
        {
            header = ["Inicio", "Duración", "Cliente", "Conexión", "Tipo"];
            rows = _shown.ConvertAll(a => new[]
            {
                a.Start.LocalDateTime.ToString("g"),
                _log.IsOpen(a) ? "abierta" : a.End is null ? "sin final" : a.Kind == "WEB" && a.End == a.Start ? "—" : Format(a.End.Value - a.Start),
                a.Category, a.Name, a.Kind,
            });
        }
        else
        {
            var byClient = _view.SelectedIndex == 1;
            header = ["Último acceso", "Tiempo", "Cliente", byClient ? "" : "Conexión", "Accesos"];
            rows = [.. _shown.GroupBy(a => (a.Category, Name: byClient ? "" : a.Name))
                .Select(g => (g.Key, Time: AccessLog.GetTotalTime(g, GetEnd), Last: g.Max(a => a.Start), Count: g.Count()))
                .OrderByDescending(g => g.Time).ThenByDescending(g => g.Last)
                .Select(g => new[] { g.Last.LocalDateTime.ToString("g"), Format(g.Time), g.Key.Category, g.Key.Name, g.Count.ToString() })];
        }

        _header.Child = Row(header, FontWeight.SemiBold);
        _list.ItemsSource = rows;
        _summary.Text = _shown.Count == 0 ? "No hay accesos en ese periodo."
            : $"Accesos: {_shown.Count}. Tiempo con alguna sesión abierta: {Format(AccessLog.GetTotalTime(_shown, GetEnd))} (las simultáneas cuentan una vez).";
    }

    private DateTimeOffset? GetEnd(Access access) => _log.IsOpen(access) ? DateTimeOffset.Now : access.End;

    private static string Format(TimeSpan time) => time.TotalMinutes < 1 ? $"{(int)time.TotalSeconds} s"
        : time.TotalHours < 1 ? $"{(int)time.TotalMinutes} min" : $"{(int)time.TotalHours} h {time.Minutes:00} min";

    private static Grid Row(string[] cells, FontWeight weight = FontWeight.Normal)
    {
        var row = new Grid { ColumnDefinitions = new(Columns) };
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = new TextBlock { Text = cells[i], FontWeight = weight, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }

        return row;
    }

    private async Task ExportAsync()
    {
        if (_shown.Count == 0)
        {
            await MessageDialog.ShowAsync(this, "No hay accesos en ese periodo.");
            return;
        }

        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar el registro",
            SuggestedFileName = $"Accesos {DateTime.Now:yyyy-MM-dd}",
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType("Hoja de cálculo (CSV)") { Patterns = ["*.csv"] }],
        });
        if (file is null)
            return;
        try
        {
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await stream.WriteAsync(AccessLog.ToCsv(_shown, CultureInfo.CurrentCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"No se ha podido exportar: {ex.Message}");
        }
    }

    private async Task ClearAsync()
    {
        if (!await MessageDialog.ConfirmAsync(this, "¿Borrar todo el registro de accesos, no solo lo que se ve? No se puede deshacer.", "Borrar"))
            return;
        try
        {
            _log.Clear();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, $"No se ha podido borrar: {ex.Message}");
        }

        Load();
    }
}
