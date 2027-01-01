using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace RemoteConnect.Sessions;

/// <summary>Fila de la lista de ficheros.</summary>
/// <param name="IsFolder">Es una carpeta o un enlace a una.</param>
public sealed record SftpEntry(ISftpFile File, bool IsFolder, long Length)
{
    public string Icon => IsFolder ? "📁" : File.IsSymbolicLink ? "🔗" : "";
    public string Name => File.Name;
    public FontWeight Weight => IsFolder ? FontWeight.SemiBold : FontWeight.Normal;
    public string Size => IsFolder ? "" : FileNames.FormatSize(Length);
    public string Modified => File.LastWriteTime.ToString("g", CultureInfo.CurrentCulture);
}

/// <summary>Explorador de los ficheros de un servidor por SFTP.</summary>
internal sealed partial class SftpSession : UserControl, IRemoteSession
{
    private const int MaxNamesShown = 8;

    private readonly SshConnector _connector;
    private readonly Func<string> _getEditor;
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource<SessionEnd> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SftpClient? _client;
    private CancellationTokenSource? _operation;
    private string _folder = "/";
    private bool _started;
    private bool _ended;

    /// <param name="getEditor">Programa con el que editar; vacío para el del sistema.</param>
    public SftpSession(SshConnector connector, Func<string> getEditor)
    {
        _connector = connector;
        _getEditor = getEditor;
        InitializeComponent();
        _editTimer.Tick += OnEditTick;
        List.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = _operation is null && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        List.AddHandler(DragDrop.DropEvent, async (_, e) =>
            await UploadAsync(e.DataTransfer.TryGetFiles() ?? []));
        UpdateCommands();
    }

    public event Action? Connected;

    public event Action<SessionEnd>? Ended;

    public Control View => this;

    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    private List<SftpEntry> Selected => [.. List.SelectedItems!.Cast<SftpEntry>()];

    public void FocusRemote() => List.Focus();

    public void Disconnect()
    {
        _ended = true;
        _closing.Cancel();
        _finished.TrySetResult(new SessionEnd(null));
        EndEdits(keepAll: false);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_started)
            return;
        _started = true;
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        SessionEnd end;
        try
        {
            using var client = await _connector.ConnectAsync(info => new SftpClient(info), _closing.Token);
            _client = client;
            client.ErrorOccurred += (_, _) => _finished.TrySetResult(new SessionEnd("Se ha cortado la conexión con el servidor."));
            Connecting.IsVisible = false;
            Browser.IsVisible = true;
            Connected?.Invoke();
            await RunOperationAsync("Leyendo la carpeta…", token => OpenFolderAsync(client.WorkingDirectory, token));
            end = await _finished.Task;
            // Cerrar la conexión se despide del servidor, y puede tardar.
            await Task.Run(client.Dispose);
        }
        catch (SessionException ex)
        {
            end = ex.End;
        }

        _client = null;
        if (_ended)
            return;
        if (EndEdits(keepAll: true) is { Count: > 0 } edits)
            end = end with { Message = $"{end.Message}\n\nLo que estabas editando ya no se sube. Sigue en este equipo:\n{Summarize(edits)}" };
        Disconnect();
        Ended?.Invoke(end);
    }

    /// <summary>Ejecuta las operaciones de una en una, y explica los fallos.</summary>
    private async Task RunOperationAsync(string status, Func<CancellationToken, Task> operation)
    {
        if (_operation is not null || _client is null)
            return;
        using var source = _operation = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        Status.Text = status;
        UpdateCommands();
        string? problem = null;
        try
        {
            await operation(source.Token);
        }
        catch (OperationCanceledException)
        {
            problem = "Cancelado.";
        }
        catch (Exception ex) when (SshConnector.IsExpected(ex))
        {
            problem = ex is SftpPermissionDeniedException or SftpPathNotFoundException or SftpException
                ? "No se ha podido: " + SftpTransfer.Describe(ex)
                : ex.Message;
        }

        _operation = null;
        UpdateCommands();
        if (_ended)
            return;
        if (_client is { IsConnected: false })
        {
            _finished.TrySetResult(new SessionEnd("Se ha cortado la conexión con el servidor."));
            return;
        }

        ShowCount();
        if (problem is not null)
            Status.Text = problem;
    }

    private void UpdateCommands()
    {
        var busy = _operation is not null;
        Commands.IsEnabled = List.IsEnabled = !busy;
        CancelButton.IsVisible = busy;
        CancelButton.IsEnabled = true;
        Progress.IsVisible = false;
        var count = List.SelectedItems?.Count ?? 0;
        DownloadButton.IsEnabled = DeleteButton.IsEnabled = count > 0;
        RenameButton.IsEnabled = count == 1;
        EditButton.IsEnabled = count == 1 && CanEdit;
    }

    private void ShowCount()
    {
        var selected = Selected;
        Status.Text = selected.Count > 0
            ? $"{selected.Count} de {List.ItemCount} seleccionados · {FileNames.FormatSize(selected.Where(e => !e.IsFolder).Sum(e => e.Length))}"
            : $"{List.ItemCount} elementos";
    }

    // ---- Navegar ----

    private Task GoToAsync(string folder) => RunOperationAsync("Leyendo la carpeta…", token => OpenFolderAsync(folder, token));

    private async Task OpenFolderAsync(string folder, CancellationToken cancellation, string? select = null)
    {
        var client = _client!;
        var previous = client.WorkingDirectory;
        List<SftpEntry> entries;
        try
        {
            // Convierte la ruta escrita (relativa, con «..» o con enlaces) en la real.
            await client.ChangeDirectoryAsync(folder, cancellation);
            entries = [.. await Task.WhenAll((await SftpTransfer.ListAsync(client, client.WorkingDirectory, cancellation)).Select(ToEntryAsync))];
        }
        catch when (client.IsConnected)
        {
            PathBox.Text = _folder;
            await client.ChangeDirectoryAsync(previous, CancellationToken.None);
            throw;
        }

        var sameFolder = _folder == client.WorkingDirectory;
        _folder = client.WorkingDirectory;
        PathBox.Text = _folder;
        entries = [.. entries.OrderByDescending(e => e.IsFolder).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)];
        List.ItemsSource = entries;
        List.SelectedItem = entries.Find(e => e.Name == select);
        if (List.SelectedItem is { } selected)
            List.ScrollIntoView(selected);
        else if (!sameFolder && entries.Count > 0)
            List.ScrollIntoView(entries[0]);

        async Task<SftpEntry> ToEntryAsync(ISftpFile file)
        {
            var attributes = file.IsSymbolicLink ? await SftpTransfer.ResolveAsync(client, file, cancellation) : file.Attributes;
            return new SftpEntry(file, attributes?.IsDirectory == true, attributes?.Size ?? 0);
        }
    }

    private async void OnUp(object? sender, RoutedEventArgs e) => await GoUpAsync();

    private async Task GoUpAsync()
    {
        await GoToAsync(FileNames.RemoteParent(_folder));
        List.Focus();
    }

    private async void OnRefresh(object? sender, RoutedEventArgs e) => await GoToAsync(_folder);

    private async void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(PathBox.Text))
            return;
        e.Handled = true;
        await GoToAsync(PathBox.Text);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_operation is not null)
            return;
        UpdateCommands();
        ShowCount();
    }

    private async void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is SftpEntry entry)
            await OpenEntryAsync(entry);
    }

    private async Task OpenEntryAsync(SftpEntry entry)
    {
        if (!entry.IsFolder)
        {
            await DownloadAsync([entry]);
            return;
        }

        await GoToAsync(entry.File.FullName);
        List.Focus();
    }

    private async void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        Func<Task>? action = e.Key switch
        {
            Key.Enter when Selected is [var entry] => () => OpenEntryAsync(entry),
            Key.Back => GoUpAsync,
            Key.F5 => () => GoToAsync(_folder),
            Key.F4 when CanEdit => EditAsync,
            Key.F2 when Selected.Count == 1 => RenameAsync,
            Key.Delete when Selected.Count > 0 => DeleteAsync,
            _ => null,
        };
        if (action is null)
            return;
        e.Handled = true;
        await action();
    }

    // ---- Cambiar ----

    private async void OnNewFolder(object? sender, RoutedEventArgs e)
    {
        if (await AskNameAsync("Nueva carpeta", "") is { } name)
        {
            await RunOperationAsync("Creando la carpeta…", async token =>
            {
                await _client!.CreateDirectoryAsync(FileNames.CombineRemote(_folder, name), token);
                await OpenFolderAsync(_folder, token, name);
            });
        }
    }

    private async void OnRename(object? sender, RoutedEventArgs e) => await RenameAsync();

    private async Task RenameAsync()
    {
        var entry = Selected[0];
        if (await AskNameAsync("Cambiar nombre", entry.Name) is not { } name || name == entry.Name)
            return;
        await RunOperationAsync("Cambiando el nombre…", async token =>
        {
            // SftpClient.RenameFileAsync sigue los enlaces y cambiaría el nombre del fichero al que apuntan.
            await Task.Run(() => entry.File.MoveTo(FileNames.CombineRemote(_folder, name)), token);
            await OpenFolderAsync(_folder, token, name);
        });
    }

    private Task<string?> AskNameAsync(string title, string initial) => InputDialog.AskAsync(Owner, title, "Nombre", initial, name =>
        !FileNames.IsValidRemote(name) ? "El nombre no es válido."
        : name != initial && List.Items.Cast<SftpEntry>().Any(e => e.Name == name) ? "Ya existe algo con ese nombre."
        : null);

    private async void OnDelete(object? sender, RoutedEventArgs e) => await DeleteAsync();

    private async Task DeleteAsync()
    {
        var entries = Selected;
        var folders = entries.Exists(e => e.IsFolder && !e.File.IsSymbolicLink) ? " y todo el contenido de las carpetas" : "";
        if (!await MessageDialog.ConfirmAsync(Owner,
                $"¿Eliminar del servidor{folders}?\n\n{Summarize(entries.ConvertAll(e => e.Name))}\n\nNo se puede deshacer.", "Eliminar"))
            return;
        await RunOperationAsync("Eliminando…", async token =>
        {
            try
            {
                await SftpTransfer.DeleteAsync(_client!, entries.Select(e => e.File), token);
            }
            finally
            {
                // También si falla a medias: parte ya no está.
                if (_client is { IsConnected: true } && !_closing.IsCancellationRequested)
                    await OpenFolderAsync(_folder, _closing.Token);
            }
        });
    }

    // ---- Copiar ----

    private async void OnUploadFiles(object? sender, RoutedEventArgs e) => await UploadAsync(
        await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Ficheros que enviar", AllowMultiple = true }));

    private async void OnUploadFolder(object? sender, RoutedEventArgs e) => await UploadAsync(
        await Owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Carpeta que enviar" }));

    private Task UploadAsync(IEnumerable<IStorageItem> items)
    {
        // Las rutas de carpetas pueden acabar en barra, y entonces no tendrían nombre.
        var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().Select(Path.TrimEndingDirectorySeparator).ToList();
        var target = _folder;
        return paths.Count == 0
            ? Task.CompletedTask
            : CopyAsync("Enviando", token => SftpTransfer.PlanUploadAsync(_client!, paths, target, token), SftpTransfer.UploadAsync);
    }

    private async void OnDownload(object? sender, RoutedEventArgs e) => await DownloadAsync(Selected);

    private async Task DownloadAsync(List<SftpEntry> entries)
    {
        var folders = await Owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Descargar en" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } folder)
        {
            await CopyAsync("Descargando",
                token => SftpTransfer.PlanDownloadAsync(_client!, entries.Select(e => e.File), folder, token), SftpTransfer.DownloadAsync);
        }
    }

    private async Task CopyAsync(
        string verb,
        Func<CancellationToken, Task<TransferPlan>> createPlan,
        Func<SftpClient, TransferPlan, TransferProgress, CancellationToken, Task<List<string>>> copy)
    {
        string? result = null;
        List<string> problems = [];
        await RunOperationAsync("Preparando la copia…", async token =>
        {
            var plan = await Task.Run(() => createPlan(token), token);
            if (plan.Files.FindAll(f => f.Exists) is { Count: > 0 } existing)
            {
                var choice = await MessageDialog.ChooseAsync(Owner,
                    $"Estos ficheros ya existen en el destino:\n\n{Summarize(existing.ConvertAll(f => f.Target))}", "Reemplazar", "Omitirlos", "Cancelar");
                if (choice is not (0 or 1))
                    throw new OperationCanceledException();
                if (choice == 1)
                    plan.Files.RemoveAll(f => f.Exists);
            }

            var progress = new TransferProgress(plan.Files.Sum(f => f.Size));
            var clock = Stopwatch.StartNew();
            Progress.IsVisible = true;
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal, (_, _) => ShowProgress());
            timer.Start();
            try
            {
                var failed = await Task.Run(() => copy(_client!, plan, progress, token), token);
                problems = [.. plan.Problems, .. failed];
                result = $"{plan.Files.Count - failed.Count} ficheros copiados · {FileNames.FormatSize(progress.Total)}";
            }
            finally
            {
                timer.Stop();
                // También si se cancela: parte puede estar ya copiada.
                if (_client is { IsConnected: true } && !_closing.IsCancellationRequested)
                    await OpenFolderAsync(_folder, _closing.Token);
            }

            void ShowProgress()
            {
                var done = Math.Min(progress.Done, progress.Total);
                Progress.Value = progress.Total == 0 ? 0 : (double)done / progress.Total;
                var speed = (long)(done / Math.Max(clock.Elapsed.TotalSeconds, 0.1));
                Status.Text = $"{verb} {progress.FileName} · {FileNames.FormatSize(done)} de {FileNames.FormatSize(progress.Total)} · {FileNames.FormatSize(speed)}/s";
            }
        });
        if (result is null || _ended)
            return;
        Status.Text = result;
        if (problems.Count > 0)
            await MessageDialog.ShowAsync(Owner, $"No se ha copiado:\n\n{Summarize(problems)}");
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        _operation?.Cancel();
    }

    private static string Summarize(List<string> lines) => lines.Count <= MaxNamesShown
        ? string.Join('\n', lines)
        : string.Join('\n', lines.Take(MaxNamesShown)) + $"\n… y {lines.Count - MaxNamesShown} más";
}
