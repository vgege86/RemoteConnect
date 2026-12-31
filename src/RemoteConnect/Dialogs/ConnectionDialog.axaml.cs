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

    public ConnectionDialog(ConnectionProfile connection, string category, IEnumerable<string> categories, ISecretProtector protector)
    {
        _original = connection;
        _protector = protector;
        _originalPassword = connection.ProtectedPassword is { } stored ? protector.Unprotect(stored) ?? "" : "";
        InitializeComponent();

        NameBox.Text = connection.Name;
        CategoryBox.ItemsSource = categories.ToList();
        CategoryBox.Text = category;
        HostBox.Text = connection.Host;
        PortBox.Value = connection.Port;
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

    private void AddFolder(string folder, bool selected) =>
        FoldersPanel.Children.Add(new CheckBox { Content = new TextBlock { Text = folder }, Tag = folder, IsChecked = selected });

    private void OnDrivesChanged(object? sender, SelectionChangedEventArgs e)
    {
        var selected = DrivesBox.SelectedIndex == (int)DriveSharing.Selected;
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
            Name = NameBox.Text?.Trim() ?? "",
            Host = HostBox.Text?.Trim() ?? "",
            Port = (int)(PortBox.Value ?? ConnectionProfile.DefaultPort),
            UserName = UserBox.Text?.Trim() ?? "",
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
