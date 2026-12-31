using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteConnect.Core;

namespace RemoteConnect.Dialogs;

/// <summary>
/// Lista de credenciales compartidas para gestionarlas o, con <c>pickMessage</c>, elegir una: entonces devuelve la elegida.
/// </summary>
internal sealed class CredentialsDialog : Window
{
    private readonly ConnectionStore _store;
    private readonly ListBox _list = new() { Height = 220 };

    /// <param name="edit">Pide los datos y guarda; devuelve <c>null</c> si se cancela.</param>
    /// <param name="delete">Elimina, después de avisar si hace falta.</param>
    public CredentialsDialog(
        ConnectionStore store, Func<Window, Credential, Task<Credential?>> edit, Func<Window, Credential, Task> delete, string? pickMessage)
    {
        _store = store;
        Title = "Credenciales compartidas";
        Width = 520;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var picking = pickMessage is not null;
        var create = new Button { Content = "Nueva…" };
        create.Click += async (_, _) => Refresh((await edit(this, new Credential()))?.Id);
        var change = new Button { Content = "Editar…" };
        change.Click += async (_, _) => await EditSelectedAsync();
        var remove = new Button { Content = "Eliminar" };
        remove.Click += async (_, _) =>
        {
            if (Selected is { } selected)
                await delete(this, selected);
            Refresh(null);
        };
        var use = new Button { Content = "Usar esta", IsVisible = picking };
        use.Click += (_, _) => Close(Selected);
        var close = new Button { Content = picking ? "Cancelar" : "Cerrar", IsCancel = true };
        close.Click += (_, _) => Close(null);

        _list.SelectionChanged += (_, _) => change.IsEnabled = remove.IsEnabled = use.IsEnabled = Selected is not null;
        _list.DoubleTapped += async (_, _) =>
        {
            if (!picking)
                await EditSelectedAsync();
        };
        change.IsEnabled = remove.IsEnabled = use.IsEnabled = false;
        Refresh(null);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = pickMessage ?? "Al cambiar una credencial, cambia en todas las conexiones que la usan.",
                    TextWrapping = TextWrapping.Wrap,
                },
                _list,
                new DockPanel
                {
                    LastChildFill = false,
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { create, change, remove } },
                        Right(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { use, close } }),
                    },
                },
            },
        };

        async Task EditSelectedAsync()
        {
            if (Selected is not { } selected)
                return;
            await edit(this, selected);
            Refresh(selected.Id);
        }
    }

    private Credential? Selected => (_list.SelectedItem as Item)?.Credential;

    private static Control Right(Control control)
    {
        DockPanel.SetDock(control, Dock.Right);
        return control;
    }

    private void Refresh(Guid? select)
    {
        var items = _store.Credentials
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new Item(c, _store.GetCredentialUsers(c.Id).Count()))
            .ToList();
        _list.ItemsSource = items;
        _list.SelectedItem = items.Find(i => i.Credential.Id == select);
    }

    private sealed record Item(Credential Credential, int Users)
    {
        public override string ToString() => string.Join(" · ", new[]
        {
            Credential.Name,
            Credential.UserName,
            Credential.ProtectedPassword is null ? "sin contraseña" : "",
            Users switch { 0 => "sin usar", 1 => "1 conexión", _ => $"{Users} conexiones" },
        }.Where(part => part.Length > 0));
    }
}
