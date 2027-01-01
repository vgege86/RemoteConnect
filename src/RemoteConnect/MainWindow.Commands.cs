using Avalonia.Controls;
using Avalonia.Interactivity;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;
using RemoteConnect.Sessions;

namespace RemoteConnect;

/// <summary>Comandos guardados para los servidores SSH.</summary>
public sealed partial class MainWindow
{
    private void InitializeCommands() => SetCommandsMenu(CommandsButton, () => Tabs.SelectedItem as SessionTab);

    private void UpdateTabButtons() => CommandsButton.IsVisible = ConsoleButton.IsVisible = (Tabs.SelectedItem as SessionTab)?.AcceptsCommands == true;

    /// <summary>Al pulsar el botón salen los comandos guardados, que se ejecutan en la consola de <paramref name="getTab"/>.</summary>
    private void SetCommandsMenu(Button button, Func<SessionTab?> getTab) => button.Click += (_, _) =>
    {
        var menu = new MenuFlyout();
        foreach (var command in SortedCommands())
        {
            // Como texto, para que un «_» del nombre no se tome por una tecla de acceso.
            var item = new MenuItem { Header = new TextBlock { Text = command.Name } };
            ToolTip.SetTip(item, command.Text);
            item.Click += (_, _) => getTab()?.Run(command);
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        var edit = new MenuItem { Header = "Editar los comandos…" };
        edit.Click += async (_, _) => await EditCommandsAsync(DialogOwner);
        menu.Items.Add(edit);
        menu.ShowAt(button);
    };

    private IEnumerable<SavedCommand> SortedCommands() => _store.Commands.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase);

    private async Task EditCommandsAsync(Window owner) => await new CommandsDialog(_store.Commands, SaveAsync).ShowDialog(owner);

    private async void OnRunInCategory(object? sender, RoutedEventArgs e)
    {
        var category = Node<CategoryNode>(sender).Category;
        await RunCommandAsync(c => category.Connections.Contains(c));
    }

    private async void OnRunInConnection(object? sender, RoutedEventArgs e)
    {
        var id = Node<ConnectionNode>(sender).Connection.Id;
        await RunCommandAsync(c => c.Id == id);
    }

    /// <param name="isSelected">Servidores que salen marcados.</param>
    private async Task RunCommandAsync(Predicate<ConnectionProfile> isSelected)
    {
        var servers = _store.Categories.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(category => category.Connections.Where(c => c.Protocol == ConnectionProtocol.Ssh)
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new RunCommandDialog.Server(c, category.Name, isSelected(c)))).ToList();
        await new RunCommandDialog(servers, () => [.. SortedCommands()], EditCommandsAsync, async connection =>
            await PrepareAsync(connection) is var (resolved, password, _) ? (resolved, password) : null, _services).ShowDialog(this);
    }
}
