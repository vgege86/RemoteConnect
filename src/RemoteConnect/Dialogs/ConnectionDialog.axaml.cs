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
    private readonly ConnectionStore _store;
    private readonly Func<Window, Credential, Task<Credential?>> _editCredential;

    /// <param name="editCredential">Pide los datos de una credencial compartida y la guarda.</param>
    public ConnectionDialog(ConnectionProfile connection, string category, ConnectionStore store, ISecretProtector protector,
        Func<Window, Credential, Task<Credential?>> editCredential)
    {
        _store = store;
        _editCredential = editCredential;
        _original = connection;
        _protector = protector;
        _originalPassword = connection.ProtectedPassword is { } stored ? protector.Unprotect(stored) ?? "" : "";
        InitializeComponent();

        // En el orden de ConnectionProtocol.
        ProtocolBox.ItemsSource = new[] { "Escritorio remoto (RDP)", "VNC", "Consola SSH", "Página web" };
        PortBox.Value = connection.Port;
        ProtocolBox.SelectedIndex = (int)connection.Protocol;
        NameBox.Text = connection.Name;
        CategoryBox.ItemsSource = store.Categories.Select(c => c.Name).ToList();
        CategoryBox.Text = category;
        HostBox.Text = connection is { Protocol: ConnectionProtocol.Web, Host.Length: > 0 } ? connection.Address : connection.Host;
        KeyBox.Text = connection.PrivateKeyPath;
        ViewOnlyBox.IsChecked = connection.ViewOnly;
        var choices = new List<Choice> { new(null, "Ninguno: conexión directa") };
        choices.AddRange(store.GetPossibleTunnels(connection).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => new Choice(t.Id, $"{t.Name} ({t.Address})")));
        // Uno eliminado sigue a la vista: guardar no debe convertirla en directa sin que se note.
        if (choices.TrueForAll(c => c.Id != connection.TunnelId))
            choices.Add(new Choice(connection.TunnelId, "(ya no existe)"));
        TunnelBox.ItemsSource = choices;
        TunnelBox.SelectedItem = choices.Find(c => c.Id == connection.TunnelId);
        FillCredentials(connection.CredentialId, connection.GatewayCredentialId);
        GatewayBox.Text = connection.GatewayHost;
        GatewayPortBox.Value = connection.GatewayPort;
        UserBox.Text = connection.UserName;
        PasswordBox.Text = _originalPassword;
        DescriptionBox.Text = connection.Description;
        NotesBox.Text = connection.Notes;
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
        MacBox.Text = connection.MacAddress;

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
        // Una web se escribe con su dirección completa, y los demás, solo con el equipo.
        var host = HostBox.Text?.Trim() ?? "";
        if (Protocol == ConnectionProtocol.Web && host.Length > 0 && !host.Contains("://"))
            HostBox.Text = $"https://{host}";
        else if (Protocol != ConnectionProtocol.Web && host.Contains("://") && _original.WithWebAddress(host) is { } page)
            HostBox.Text = page.Host;
        // La cuenta de los otros tipos no suele ser la de una web ni la de VNC, que además la protege mucho peor.
        if (e.RemovedItems.Count > 0 && Protocol is ConnectionProtocol.Vnc or ConnectionProtocol.Web)
            CredentialBox.SelectedIndex = 0;

        bool rdp = Protocol == ConnectionProtocol.Rdp, vnc = Protocol == ConnectionProtocol.Vnc, ssh = Protocol == ConnectionProtocol.Ssh, web = Protocol == ConnectionProtocol.Web;
        HostLabel.Text = web ? "Dirección" : "Equipo";
        HostBox.PlaceholderText = web ? "https://192.168.1.1" : "Nombre o dirección IP";
        PasswordBox.PlaceholderText = web ? "Opcional, para copiarla" : "Vacía: se pedirá al conectar";
        PortLabel.IsVisible = PortBox.IsVisible = !web;
        WebNote.IsVisible = web;
        UserBox.PlaceholderText = rdp ? @"usuario o DOMINIO\usuario" : null;
        KeyLabel.IsVisible = KeyPanel.IsVisible = ssh;
        VncNote.IsVisible = ViewOnlyBox.IsVisible = vnc;
        ResourcesTitle.IsVisible = ClipboardBox.IsVisible = ScreenPanel.IsVisible = rdp || vnc;
        PrintersBox.IsVisible = DrivesPanel.IsVisible = KeysBox.IsVisible = rdp;
        VerifyBox.IsVisible = rdp || ssh;
        GatewayPanel.IsVisible = rdp;
        UpdateAccount();
        UpdateFolders();
    }

    private Guid? GatewayCredentialId => (GatewayCredentialBox.SelectedItem as Choice)?.Id;

    private Guid? CredentialId => (CredentialBox.SelectedItem as Choice)?.Id;

    private void FillCredentials(Guid? selected, Guid? gateway)
    {
        List<Choice> shared = [.. _store.Credentials.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new Choice(c.Id, c.UserName.Length > 0 ? $"{c.Name} ({c.UserName})" : c.Name))];
        Fill(CredentialBox, "Propia de esta conexión", selected);
        Fill(GatewayCredentialBox, "La misma cuenta del equipo", gateway);

        void Fill(ComboBox box, string none, Guid? id)
        {
            List<Choice> choices = [new(null, none), .. shared];
            box.ItemsSource = choices;
            box.SelectedItem = choices.Find(c => c.Id == id) ?? choices[0];
        }
    }

    private void OnCredentialChanged(object? sender, SelectionChangedEventArgs e) => UpdateAccount();

    private void UpdateAccount()
    {
        var own = CredentialId is null;
        UserLabel.IsVisible = UserBox.IsVisible = own && Protocol != ConnectionProtocol.Vnc;
        PasswordLabel.IsVisible = PasswordBox.IsVisible = own;
        CredentialButton.Content = own ? "Compartir…" : "Editar…";
        ToolTip.SetTip(CredentialButton, own ? "Crear una credencial para usarla en varias conexiones" : "Cambiarla en todas las conexiones que la usan");
    }

    private async void OnCredentialButton(object? sender, RoutedEventArgs e)
    {
        var password = PasswordBox.Text ?? "";
        var credential = _store.Credentials.Find(c => c.Id == CredentialId) ?? new Credential
        {
            Name = CategoryBox.Text?.Trim() ?? "",
            UserName = UserBox.IsVisible ? UserBox.Text?.Trim() ?? "" : "",
            ProtectedPassword = password.Length > 0 ? _protector.Protect(password) : null,
        };
        if (await _editCredential(this, credential) is { } saved)
            FillCredentials(saved.Id, GatewayCredentialId);
    }

    private async void OnChooseKey(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Clave privada" });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            KeyBox.Text = path;
    }

    private sealed record Choice(Guid? Id, string Name)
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
        var gateway = Protocol == ConnectionProtocol.Rdp ? GatewayBox.Text?.Trim() ?? "" : "";
        var connection = _original with
        {
            GatewayHost = gateway,
            GatewayPort = (int)(GatewayPortBox.Value ?? ConnectionProfile.DefaultGatewayPort),
            GatewayCredentialId = gateway.Length > 0 ? GatewayCredentialId : null,
            Protocol = Protocol,
            Name = NameBox.Text?.Trim() ?? "",
            Host = HostBox.Text?.Trim() ?? "",
            Port = (int)(PortBox.Value ?? ConnectionProfile.DefaultPort(Protocol)),
            CredentialId = CredentialId,
            UserName = CredentialId is not null || Protocol == ConnectionProtocol.Vnc ? "" : UserBox.Text?.Trim() ?? "",
            PrivateKeyPath = Protocol == ConnectionProtocol.Ssh ? KeyBox.Text?.Trim() ?? "" : "",
            TunnelId = (TunnelBox.SelectedItem as Choice)?.Id,
            ViewOnly = ViewOnlyBox.IsChecked == true,
            // Sin cambios se conserva lo guardado, incluso si aquí no se ha podido descifrar.
            ProtectedPassword = CredentialId is not null ? null
                : password == _originalPassword ? _original.ProtectedPassword
                : password.Length == 0 ? null
                : _protector.Protect(password),
            Description = DescriptionBox.Text?.Trim() ?? "",
            Notes = NotesBox.Text ?? "",
            ShareClipboard = ClipboardBox.IsChecked == true,
            SharePrinters = PrintersBox.IsChecked == true,
            DriveSharing = (DriveSharing)DrivesBox.SelectedIndex,
            SharedFolders = [.. FoldersPanel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!)],
            ResolutionMode = FixedBox.IsChecked == true ? ResolutionMode.Fixed : ResolutionMode.Adaptive,
            FixedWidth = (int)(WidthBox.Value ?? _original.FixedWidth),
            FixedHeight = (int)(HeightBox.Value ?? _original.FixedHeight),
            SendWindowsKeys = KeysBox.IsChecked == true,
            VerifyServer = VerifyBox.IsChecked == true,
            MacAddress = MacBox.Text?.Trim() ?? "",
        };

        var category = CategoryBox.Text?.Trim() ?? "";
        string? problem = null;
        if (Protocol == ConnectionProtocol.Web)
        {
            if (connection.WithWebAddress(connection.Host) is { } web)
                connection = web;
            else
                problem = "Escribe la dirección completa de la página, que empieza por http:// o https://, sin usuario ni contraseña.";
        }

        Error.Text = problem ?? connection.Validate() ?? (category.Length == 0 ? "La categoría es obligatoria." : null);
        Error.IsVisible = Error.Text is not null;
        if (Error.Text is null)
            Close(new Result(connection, category));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
