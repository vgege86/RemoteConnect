using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;

namespace RemoteConnect.Dialogs;

/// <summary>Lista de comandos guardados, para añadirlos, cambiarlos y eliminarlos.</summary>
internal sealed class CommandsDialog : Window
{
    private readonly List<SavedCommand> _commands;
    private readonly ListBox _list = new() { Height = 260 };

    /// <param name="commands">Se modifica directamente.</param>
    /// <param name="save">Guarda los cambios en disco.</param>
    public CommandsDialog(List<SavedCommand> commands, Func<Task> save)
    {
        _commands = commands;
        Title = "Comandos para SSH";
        Width = 560;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var create = new Button { Content = "Nuevo…" };
        create.Click += async (_, _) => await EditAsync(new SavedCommand());
        var change = new Button { Content = "Editar…", IsEnabled = false };
        change.Click += async (_, _) => await EditSelectedAsync();
        var remove = new Button { Content = "Eliminar", IsEnabled = false };
        remove.Click += async (_, _) =>
        {
            if (Selected is not { } selected || !await MessageDialog.ConfirmAsync(this, $"¿Eliminar el comando «{selected.Name}»?", "Eliminar"))
                return;
            _commands.Remove(selected);
            await save();
            Refresh(null);
        };
        var close = new Button { Content = "Cerrar", IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);

        _list.SelectionChanged += (_, _) => change.IsEnabled = remove.IsEnabled = Selected is not null;
        _list.DoubleTapped += async (_, _) => await EditSelectedAsync();
        Refresh(null);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = "Salen en el botón «Comandos» de cada consola. No van cifrados: no pongas contraseñas.", TextWrapping = TextWrapping.Wrap,
                },
                _list,
                new DockPanel
                {
                    LastChildFill = false,
                    Children = { close, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { create, change, remove } } },
                },
            },
        };

        async Task EditSelectedAsync()
        {
            if (Selected is { } selected)
                await EditAsync(selected);
        }

        async Task EditAsync(SavedCommand command)
        {
            var dialog = new CommandDialog(command, name => _commands.Exists(
                c => c.Id != command.Id && string.Equals(c.Name, name, StringComparison.CurrentCultureIgnoreCase)));
            if (await dialog.ShowDialog<SavedCommand?>(this) is not { } result)
                return;
            var index = _commands.FindIndex(c => c.Id == result.Id);
            if (index >= 0)
                _commands[index] = result;
            else
                _commands.Add(result);
            await save();
            Refresh(result.Id);
        }
    }

    private SavedCommand? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as SavedCommand;

    private void Refresh(Guid? select)
    {
        var items = _commands.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c => new ListBoxItem
        {
            Tag = c,
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = c.Name },
                    new TextBlock
                    {
                        Text = c.Text.ReplaceLineEndings(" ⏎ "), FontSize = 11, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                },
            },
        }).ToList();
        _list.ItemsSource = items;
        _list.SelectedItem = items.Find(i => ((SavedCommand)i.Tag!).Id == select);
    }
}

/// <summary>Crea o edita un comando.</summary>
internal sealed class CommandDialog : Window
{
    public static readonly FontFamily Monospace = new("Cascadia Mono, Consolas, DejaVu Sans Mono, Liberation Mono, monospace");

    public CommandDialog(SavedCommand command, Predicate<string> isNameTaken)
    {
        Title = "Comando";
        Width = 520;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var name = new TextBox { Text = command.Name, PlaceholderText = "Espacio en disco" };
        var text = new TextBox { Text = command.Text, PlaceholderText = "df -h", AcceptsReturn = true, Height = 130, FontFamily = Monospace };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var accept = new Button { Content = "Guardar", IsDefault = true };
        accept.Click += (_, _) =>
        {
            var result = command with { Name = name.Text?.Trim() ?? "", Text = text.Text?.Trim() ?? "" };
            error.Text = result.Validate() ?? (isNameTaken(result.Name) ? "Ya existe un comando con ese nombre." : null);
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
                new TextBlock { Text = "Comando" }, text,
                new TextBlock { Text = "Al elegirlo en una consola se ejecuta sin preguntar.", Opacity = 0.7 },
                error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel },
                },
            },
        };
    }
}
