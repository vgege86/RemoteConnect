using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using RemoteConnect.Core;
using RemoteConnect.Platform;

namespace RemoteConnect.Dialogs;

public sealed partial class ConnectionDialog : Window
{
    private readonly ConnectionProfile _original;
    private readonly ISecretProtector _protector;
    private readonly string _originalPassword;

    public ConnectionDialog(ConnectionProfile connection, string category, IEnumerable<string> categories, ISecretProtector protector,
        IEnumerable<ConnectionProfile> tunnels)
    {
        _original = connection;
        _protector = protector;
        _originalPassword = connection.ProtectedPassword is { } stored ? protector.Unprotect(stored) ?? "" : "";
        InitializeComponent();

        // En el orden de ConnectionProtocol.
        ProtocolBox.ItemsSource = new[] { "Escritorio remoto (RDP)", "VNC", "Consola SSH" };
        PortBox.Value = connection.Port;
        ProtocolBox.SelectedIndex = (int)connection.Protocol;
        NameBox.Text = connection.Name;
        CategoryBox.ItemsSource = categories.ToList();
        CategoryBox.Text = category;
        HostBox.Text = connection.Host;
        KeyBox.Text = connection.PrivateKeyPath;
        ViewOnlyBox.IsChecked = connection.ViewOnly;
        var choices = new List<TunnelChoice> { new(null, "Ninguno: conexión directa") };
        choices.AddRange(tunnels.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => new TunnelChoice(t.Id, $"{t.Name} ({t.Address})")));
        // Uno eliminado sigue a la vista: guardar no debe convertirla en directa sin que se note.
        if (choices.TrueForAll(c => c.Id != connection.TunnelId))
            choices.Add(new TunnelChoice(connection.TunnelId, "(ya no existe)"));
        TunnelBox.ItemsSource = choices;
        TunnelBox.SelectedItem = choices.Find(c => c.Id == connection.TunnelId);
        UserBox.Text = connection.UserName;
        PasswordBox.Text = _originalPassword;
        DescriptionBox.Text = connection.Description;
        ClipboardBox.IsChecked = connection.ShareClipboard;
        PrintersBox.IsChecked = connection.SharePrinters;
        // En el orden de DriveSharing.
        DrivesBox.ItemsSource = new[] { "No compartir", LocalSystem.AllDrivesLabel, "Solo las marcadas" };
        DrivesBox.SelectedIndex = (int)connection.DriveSharing;
        AdaptiveBox.IsChecked = connection.ResolutionMode == ResolutionMode.Adaptive;
        FixedBox.IsChecked = connection.ResolutionMode == ResolutionMode.Fixed;
        WidthBox.Value = connection.FixedWidth;
        HeightBox.Value = connection.FixedHeight;
        KeysBox.IsChecked = connection.SendWindowsKeys;
        VerifyBox.IsChecked = connection.VerifyServer;

        // Las guardadas se muestran aunque ahora no existan (un USB sin conectar, por ejemplo).
        foreach (var folder in LocalSystem.GetShareableFolders().Union(connection.SharedFolders))
            AddFolder(folder, connection.SharedFolders.Contains(folder));

        Opened += (_, _) => NameBox.Focus();
    }

    public sealed record Result(ConnectionProfile Connection, string Category);

    private ConnectionProtocol Protocol => (ConnectionProtocol)ProtocolBox.SelectedIndex;

    private void OnProtocolChanged(object? sender, SelectionChangedEventArgs e)
    {
        // El puerto solo se cambia si era el habitual del tipo anterior.
        if (e.RemovedItems.Count > 0 && ProtocolBox.ItemsSource is string[] names
            && PortBox.Value == ConnectionProfile.DefaultPort((ConnectionProtocol)Array.IndexOf(names, e.RemovedItems[0])))
            PortBox.Value = ConnectionProfile.DefaultPort(Protocol);

        bool rdp = Protocol == ConnectionProtocol.Rdp, vnc = Protocol == ConnectionProtocol.Vnc, ssh = Protocol == ConnectionProtocol.Ssh;
        UserLabel.IsVisible = UserBox.IsVisible = !vnc;
        UserBox.PlaceholderText = rdp ? @"usuario o DOMINIO\usuario" : null;
        KeyLabel.IsVisible = KeyPanel.IsVisible = ssh;
        VncNote.IsVisible = ViewOnlyBox.IsVisible = vnc;
        ResourcesTitle.IsVisible = ClipboardBox.IsVisible = ScreenPanel.IsVisible = !ssh;
        PrintersBox.IsVisible = DrivesPanel.IsVisible = KeysBox.IsVisible = rdp;
        AdvancedTitle.IsVisible = VerifyBox.IsVisible = !vnc;
        UpdateFolders();
    }

    private async void OnChooseKey(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Clave privada" });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            KeyBox.Text = path;
    }

    private sealed record TunnelChoice(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }

    private void AddFolder(string folder, bool selected) =>
        FoldersPanel.Children.Add(new CheckBox { Content = new TextBlock { Text = folder }, Tag = folder, IsChecked = selected });

    private void OnDrivesChanged(object? sender, SelectionChangedEventArgs e) => UpdateFolders();

    private void UpdateFolders()
    {
        var selected = Protocol == ConnectionProtocol.Rdp && DrivesBox.SelectedIndex == (int)DriveSharing.Selected;
        FoldersPanel.IsVisible = selected;
        AddFolderButton.IsVisible = selected && LocalSystem.CanShareAnyFolder;
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Carpeta que compartir" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path)
            return;
        if (FoldersPanel.Children.OfType<CheckBox>().FirstOrDefault(c => (string)c.Tag! == path) is { } existing)
            existing.IsChecked = true;
        else
            AddFolder(path, true);
    }

    private void OnAccept(object? sender, RoutedEventArgs e)
    {
        var password = PasswordBox.Text ?? "";
        var connection = _original with
        {
            Protocol = Protocol,
            Name = NameBox.Text?.Trim() ?? "",
            Host = HostBox.Text?.Trim() ?? "",
            Port = (int)(PortBox.Value ?? ConnectionProfile.DefaultPort(Protocol)),
            UserName = Protocol == ConnectionProtocol.Vnc ? "" : UserBox.Text?.Trim() ?? "",
            PrivateKeyPath = Protocol == ConnectionProtocol.Ssh ? KeyBox.Text?.Trim() ?? "" : "",
            TunnelId = (TunnelBox.SelectedItem as TunnelChoice)?.Id,
            ViewOnly = ViewOnlyBox.IsChecked == true,
            // Sin cambios se conserva lo guardado, incluso si aquí no se ha podido descifrar.
            ProtectedPassword = password == _originalPassword ? _original.ProtectedPassword
                : password.Length == 0 ? null
                : _protector.Protect(password),
            Description = DescriptionBox.Text?.Trim() ?? "",
            ShareClipboard = ClipboardBox.IsChecked == true,
            SharePrinters = PrintersBox.IsChecked == true,
            DriveSharing = (DriveSharing)DrivesBox.SelectedIndex,
            SharedFolders = [.. FoldersPanel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!)],
            ResolutionMode = FixedBox.IsChecked == true ? ResolutionMode.Fixed : ResolutionMode.Adaptive,
            FixedWidth = (int)(WidthBox.Value ?? _original.FixedWidth),
            FixedHeight = (int)(HeightBox.Value ?? _original.FixedHeight),
            SendWindowsKeys = KeysBox.IsChecked == true,
            VerifyServer = VerifyBox.IsChecked == true,
        };

        var category = CategoryBox.Text?.Trim() ?? "";
        Error.Text = connection.Validate() ?? (category.Length == 0 ? "La categoría es obligatoria." : null);
        Error.IsVisible = Error.Text is not null;
        if (Error.Text is null)
            Close(new Result(connection, category));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
