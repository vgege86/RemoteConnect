using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RemoteConnect.Core;

namespace RemoteConnect.Dialogs;

/// <param name="Last">Última vez que salió bien.</param>
internal sealed record SyncStatus(string? Error, DateTime? Last);

/// <summary>Listas que usa este equipo.</summary>
internal sealed class SyncDialog : Window
{
    private readonly Func<List<Item>> _getItems;
    private readonly ListBox _list = new() { Height = 200 };
    private readonly TextBlock _empty = new()
    {
        Text = "Este equipo no usa ninguna lista.", Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    public SyncDialog(
        Func<List<Item>> getItems, Func<Window, Task> create, Func<Window, Task> join, Func<Window, Guid, Task> recover, Func<Window, Guid, Task> leave, Func<Task> sync)
    {
        _getItems = getItems;
        Title = "Sincronización";
        Width = 620;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Button recoverButton = null!, leaveButton = null!, syncButton = null!;
        var createButton = Button("Crear…", () => create(this));
        var joinButton = Button("Unirse a una…", () => join(this));
        recoverButton = Button("Recuperar…", () => recover(this, Selected!.List.Id));
        leaveButton = Button("Dejar de usar…", () => leave(this, Selected!.List.Id));
        syncButton = Button("Sincronizar ahora", sync);
        var close = new Button { Content = "Cerrar", IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        _list.SelectionChanged += (_, _) => UpdateButtons();
        Refresh();
        UpdateButtons();

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = "Una lista mantiene iguales las conexiones de varios equipos, tuyos o de otras personas, a través de una carpeta que todos vean: "
                        + "OneDrive, Dropbox, una unidad de red… Lo que se guarda en ella va cifrado.",
                    TextWrapping = TextWrapping.Wrap,
                },
                new Panel { Children = { _list, _empty } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { recoverButton, leaveButton } },
                new DockPanel
                {
                    LastChildFill = false,
                    Children = { close, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { createButton, joinButton, syncButton } } },
                },
            },
        };

        void UpdateButtons()
        {
            recoverButton.IsEnabled = leaveButton.IsEnabled = Selected is not null;
            syncButton.IsEnabled = _list.ItemCount > 0;
        }

        Button Button(string text, Func<Task> action)
        {
            var button = new Button { Content = text };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                await action();
                button.IsEnabled = true;
                Refresh();
                UpdateButtons();
            };
            return button;
        }
    }

    private Item? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as Item;

    private void Refresh()
    {
        var selected = Selected?.List.Id;
        var items = _getItems().OrderBy(i => i.List.Name, StringComparer.CurrentCultureIgnoreCase).Select(i => new ListBoxItem
        {
            Tag = i,
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = i.List.Name },
                    new TextBlock { Text = i.Describe(), FontSize = 11, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock
                    {
                        Text = i.Status switch
                        {
                            { Error: { } error } => error,
                            { Last: { } last } => $"Sincronizada a las {last:t}",
                            _ => "Aún sin sincronizar",
                        },
                        FontSize = 11, TextWrapping = TextWrapping.Wrap,
                        [i.Status?.Error is null ? OpacityProperty : TextBlock.ForegroundProperty] = i.Status?.Error is null ? 0.6 : Brushes.IndianRed,
                    },
                },
            },
        }).ToList();
        _list.ItemsSource = items;
        _list.SelectedItem = items.Find(i => ((Item)i.Tag!).List.Id == selected) ?? items.FirstOrDefault();
        _empty.IsVisible = items.Count == 0;
    }

    /// <param name="Categories">Cuántas categorías compartidas hay en este equipo.</param>
    public sealed record Item(SyncList List, SyncStatus? Status, int Categories)
    {
        public string Describe() =>
            (List.Everything ? "Mis equipos: todo" : $"Compartida: {Categories} {(Categories == 1 ? "categoría" : "categorías")}")
            + (List.SharePasswords ? ", con contraseñas" : ", sin contraseñas") + " · " + List.Folder;
    }

    /// <summary>Campo para escribir o elegir una carpeta.</summary>
    internal static DockPanel FolderBox(Window window, TextBox box)
    {
        var choose = new Button { Content = "Elegir…", Margin = new Thickness(8, 0, 0, 0) };
        choose.Click += async (_, _) =>
        {
            var picked = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Carpeta de la lista" });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
                box.Text = path;
        };
        DockPanel.SetDock(choose, Dock.Right);
        return new DockPanel { Children = { choose, box } };
    }

    internal static TextBlock Note(string text) => new() { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
}

/// <summary>Crea una lista en una carpeta.</summary>
internal sealed class CreateSyncDialog : Window
{
    public CreateSyncDialog(IReadOnlyList<Category> categories, bool hasPersonal)
    {
        Title = "Crear una lista";
        Width = 500;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var mine = new RadioButton { Content = "Para mis equipos, con todo lo que tengo", GroupName = "kind", IsChecked = !hasPersonal, IsEnabled = !hasPersonal };
        var shared = new RadioButton { Content = "Para compartir con otras personas las categorías que elija", GroupName = "kind", IsChecked = hasPersonal };
        var name = new TextBox { Text = hasPersonal ? "" : "Mis equipos", PlaceholderText = "Soporte" };
        var folder = new TextBox { PlaceholderText = "OneDrive, Dropbox, una unidad de red…" };
        var password = new TextBox { PasswordChar = '●', PlaceholderText = "Contraseña de la lista" };
        var repeat = new TextBox { PasswordChar = '●', PlaceholderText = "Repetir la contraseña" };
        var passwords = new CheckBox { Content = "Incluir las contraseñas guardadas", IsChecked = !hasPersonal };
        var passwordsNote = SyncDialog.Note("");
        var checks = categories.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new CheckBox { Content = new TextBlock { Text = c.Name }, Tag = c.Id }).ToList();
        var categoryList = new StackPanel();
        categoryList.Children.AddRange(checks);
        var categoryPanel = new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = checks.Count > 0 ? "Categorías" : "No hay categorías que compartir; podrás añadirlas después." }, new ScrollViewer { MaxHeight = 120, Content = categoryList } },
        };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var accept = new Button { Content = "Crear", IsDefault = true };
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        accept.Click += async (_, _) =>
        {
            var (everything, title, parent, secret) = (mine.IsChecked == true, name.Text?.Trim() ?? "", folder.Text?.Trim() ?? "", password.Text ?? "");
            error.Text = title.Length == 0 ? "Escribe un nombre para la lista."
                : title.Any(char.IsControl) || title.Length > 60 ? "El nombre es demasiado largo o tiene caracteres no válidos."
                : !Path.IsPathFullyQualified(parent) ? "Elige la carpeta que ven todos los equipos."
                : secret.Length < SyncFolder.MinPasswordLength ? $"La contraseña debe tener al menos {SyncFolder.MinPasswordLength} caracteres."
                : secret != (repeat.Text ?? "") ? "Las contraseñas no coinciden."
                : null;
            if (error.Text is null)
            {
                accept.IsEnabled = false;
                try
                {
                    var include = passwords.IsChecked == true;
                    var list = await Task.Run(() => SyncFolder.Create(parent, title, everything, include, secret));
                    Close(new Result(everything ? list : list with { Categories = [.. checks.Where(c => c.IsChecked == true).Select(c => (Guid)c.Tag!)] }, secret));
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    error.Text = ex.Message;
                }

                accept.IsEnabled = true;
            }

            error.IsVisible = true;
        };
        mine.IsCheckedChanged += (_, _) =>
        {
            passwords.IsChecked = mine.IsChecked;
            if (mine.IsChecked != true && name.Text == "Mis equipos")
                name.Text = "";
            Update();
        };
        Update();
        Opened += (_, _) => name.Focus();

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                mine, shared,
                new TextBlock { Text = "Nombre" }, name,
                new TextBlock { Text = "Carpeta" }, SyncDialog.FolderBox(this, folder),
                new TextBlock { Text = "Contraseña" }, password, repeat,
                SyncDialog.Note("Hará falta en cada equipo. No se puede cambiar ni recuperar: si se olvida, habrá que crear otra lista."),
                categoryPanel, passwords, passwordsNote, error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel },
                },
            },
        };

        void Update()
        {
            categoryPanel.IsVisible = mine.IsChecked != true;
            passwordsNote.Text = mine.IsChecked == true
                ? "Sin ellas, tendrás que escribirlas una vez en cada equipo."
                : "Sin ellas, cada persona pone las suyas. Comparte solo con gente de confianza: cualquiera que use la lista puede cambiarla.";
        }
    }

    public sealed record Result(SyncList List, string Password);
}

/// <summary>Empieza a usar una lista que ya existe.</summary>
internal sealed class JoinSyncDialog : Window
{
    public JoinSyncDialog()
    {
        Title = "Unirse a una lista";
        Width = 480;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var folder = new TextBox { PlaceholderText = "La que se llama «RemoteConnect - …»" };
        var password = new TextBox { PasswordChar = '●' };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var accept = new Button { Content = "Unirse", IsDefault = true };
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        accept.Click += async (_, _) =>
        {
            var (path, secret) = (folder.Text?.Trim() ?? "", password.Text ?? "");
            accept.IsEnabled = false;
            try
            {
                if (!Path.IsPathFullyQualified(path))
                    throw new IOException("Elige la carpeta de la lista.");
                var list = await Task.Run(() => SyncFolder.Open(path, secret));
                Close(new CreateSyncDialog.Result(list, secret));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CollectionPasswordException)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }

            accept.IsEnabled = true;
        };
        Opened += (_, _) => folder.Focus();

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Carpeta" }, SyncDialog.FolderBox(this, folder),
                new TextBlock { Text = "Contraseña de la lista" }, password,
                error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel },
                },
            },
        };
    }
}

/// <summary>Elige en qué lista está una categoría.</summary>
internal sealed class ShareDialog : Window
{
    public ShareDialog(string category, IReadOnlyList<SyncList> lists, SyncList? current)
    {
        Title = "Compartir";
        Width = 440;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        SyncList?[] options = [null, .. lists.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)];
        var choice = new ComboBox
        {
            ItemsSource = options.Select(l => l is null ? "No compartir" : l.Name + (l.SharePasswords ? " (con contraseñas)" : " (sin contraseñas)")).ToList(),
            SelectedIndex = Array.FindIndex(options, l => l?.Id == current?.Id), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var accept = new Button { Content = "Aceptar", IsDefault = true };
        accept.Click += (_, _) => Close(new Result(options[choice.SelectedIndex]));
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        cancel.Click += (_, _) => Close(null);
        Opened += (_, _) => choice.Focus();

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = $"Compartir «{category}» en la lista", TextWrapping = TextWrapping.Wrap }, choice,
                SyncDialog.Note("Los que usen la lista verán y podrán cambiar sus conexiones, notas y usuarios, y las credenciales que usen."),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { accept, cancel },
                },
            },
        };
    }

    /// <param name="List"><c>null</c> para no compartirla.</param>
    public sealed record Result(SyncList? List);
}

/// <summary>Lo borrado y lo sustituido en los últimos días.</summary>
internal sealed class RecoverDialog : Window
{
    private readonly Func<SyncDocument> _getDocument;
    private readonly ListBox _list = new() { Height = 300 };
    private readonly TextBlock _empty = new()
    {
        Text = "No hay nada que recuperar.", Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <param name="restore">Devuelve <c>false</c> si no se ha podido.</param>
    public RecoverDialog(string list, Func<SyncDocument> getDocument, Func<SyncEntry, Task<bool>> restore)
    {
        _getDocument = getDocument;
        Title = $"Recuperar de «{list}»";
        Width = 620;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var recover = new Button { Content = "Recuperar", IsEnabled = false };
        recover.Click += async (_, _) =>
        {
            if ((_list.SelectedItem as ListBoxItem)?.Tag is not SyncEntry entry)
                return;
            recover.IsEnabled = false;
            if (!await restore(entry))
                await MessageDialog.ShowAsync(this, "No se ha podido recuperar: ya está igual en la lista, o falta la categoría o la credencial que usaba.");
            Refresh();
        };
        var close = new Button { Content = "Cerrar", IsCancel = true };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        _list.SelectionChanged += (_, _) => recover.IsEnabled = _list.SelectedItem is not null;
        Refresh();

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = $"Lo que se ha eliminado en los últimos {SyncEngine.KeepDays} días, y los cambios que se sustituyeron porque otro equipo tocó lo mismo "
                        + "a la vez. Lo que recuperes vuelve a todos los equipos.",
                    TextWrapping = TextWrapping.Wrap,
                },
                new Panel { Children = { _list, _empty } },
                new DockPanel { LastChildFill = false, Children = { close, recover } },
            },
        };
    }

    private void Refresh()
    {
        var document = _getDocument();
        var entries = document.Entries.ToDictionary(e => e.Id);
        var items = document.Entries.Where(e => e.Deleted && e.HasContent)
            .Select(e => (e.Time, Entry: e, Text: $"Eliminado en {e.Machine}"))
            .Concat(document.Replaced.Where(r => entries.GetValueOrDefault(r.Entry.Id)?.IsSameAs(r.Entry) != true).Select(r => (Time: r.Date, r.Entry,
                Text: $"Cambio de {r.Entry.Machine}, sustituido por el de {r.Winner}" + (entries.GetValueOrDefault(r.Entry.Id) is { HasContent: true } now ? SyncDifferences.Describe(r.Entry, now) : ""))))
            .OrderByDescending(i => i.Time)
            .Select(i => new ListBoxItem
            {
                Tag = i.Entry,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = Describe(i.Entry, entries) },
                        new TextBlock { Text = $"{i.Time.ToLocalTime():g} · {i.Text}", FontSize = 11, Opacity = 0.6, TextWrapping = TextWrapping.Wrap },
                    },
                },
            }).ToList();
        _list.ItemsSource = items;
        _empty.IsVisible = items.Count == 0;
    }

    private static string Describe(SyncEntry entry, Dictionary<Guid, SyncEntry> entries) => entry.Kind switch
    {
        SyncKind.Category => $"Categoría «{entry.Name}», con las conexiones que se borraron con ella",
        SyncKind.Connection => $"{entry.Name} ({entry.Connection!.Address})" + (entries.GetValueOrDefault(entry.CategoryId!.Value)?.CategoryName is { } category ? $", de «{category}»" : ""),
        SyncKind.Credential => $"Credencial «{entry.Name}»",
        _ => $"Comando «{entry.Name}»",
    };
}
