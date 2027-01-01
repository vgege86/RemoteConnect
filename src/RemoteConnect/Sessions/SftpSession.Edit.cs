using Avalonia.Interactivity;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;
using RemoteConnect.Platform;
using Renci.SshNet.Common;

namespace RemoteConnect.Sessions;

/// <summary>Editar ficheros del servidor con un programa de este equipo: cada vez que se guardan, se suben.</summary>
internal sealed partial class SftpSession
{
    private const long MaxEditSize = 20 * 1024 * 1024;

    private readonly List<RemoteEdit> _edits = [];
    private readonly DispatcherTimer _editTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _askingAboutEdit;

    /// <summary>Ficheros que se han abierto para editarlos.</summary>
    public IReadOnlyList<string> EditedFiles => _edits.ConvertAll(e => e.Name);

    public IReadOnlyList<string> UnsentEdits => [.. _edits.Where(e => e.HasChanges).Select(e => e.Local)];

    private bool CanEdit => Selected is [{ IsFolder: false }];

    private async void OnEdit(object? sender, RoutedEventArgs e) => await EditAsync();

    private async Task EditAsync()
    {
        var entry = Selected[0];
        if (entry.Length > MaxEditSize)
        {
            await MessageDialog.ShowAsync(Owner, $"«{entry.Name}» es demasiado grande para editarlo aquí ({FileNames.FormatSize(entry.Length)}). Descárgalo.");
            return;
        }

        RemoteEdit? edit = null;
        string? problem = null;
        await RunOperationAsync($"Abriendo {entry.Name}…", async token =>
        {
            var path = entry.File.FullName;
            var attributes = await _client!.GetAttributesAsync(path, token);
            if (!attributes.IsRegularFile)
            {
                problem = $"«{entry.Name}» no es un fichero normal.";
                return;
            }

            var server = (attributes.Size, attributes.LastWriteTimeUtc);
            var current = _edits.Find(x => x.Remote == path);
            // Con cambios sin subir, o sin nada nuevo en el servidor, se sigue con la copia que hay.
            if (current is not null && File.Exists(current.Local) && (current.HasChanges || current.Server == server))
            {
                edit = current;
                return;
            }

            var local = current?.Local;
            if (local is null)
            {
                // En Linux solo puede leerla este usuario.
                var folder = Directory.CreateTempSubdirectory("remoteconnect-").FullName;
                local = Path.Combine(folder, FileNames.ToLocal(entry.Name, OperatingSystem.IsWindows(), FileNames.CreateUsedSet(true)) ?? "fichero");
            }

            var plan = new TransferPlan();
            plan.Files.Add(new TransferFile(path, local, attributes.Size, false, attributes.LastWriteTimeUtc));
            var failed = await Task.Run(() => SftpTransfer.DownloadAsync(_client!, plan, new TransferProgress(attributes.Size), token), token);
            if (failed.Count > 0)
            {
                problem = $"No se ha podido abrir:\n\n{failed[0]}";
                return;
            }

            if (current is not null)
                _edits.Remove(current);
            edit = new RemoteEdit(path, entry.Name, local) { Server = server };
            edit.Uploaded = edit.Stamp;
            _edits.Add(edit);
        });

        if (edit is not null && !_ended)
        {
            try
            {
                var (editor, file) = (_getEditor(), edit.Local);
                await Task.Run(() => LocalSystem.OpenInEditor(editor, file));
                _editTimer.Start();
            }
            catch (IOException ex)
            {
                _edits.Remove(edit);
                edit.Delete();
                problem = ex.Message;
            }

            ShowEdits();
        }

        if (problem is not null && !_ended)
            await MessageDialog.ShowAsync(Owner, problem);
    }

    private void ShowEdits()
    {
        Editing.IsVisible = _edits.Count > 0;
        Editing.Text = $"Editando {string.Join(", ", EditedFiles)}. Lo que guardes en el editor se sube solo mientras esta pestaña siga abierta.";
    }

    private async void OnEditTick(object? sender, EventArgs e)
    {
        if (_operation is not null || _askingAboutEdit || _client is null)
            return;
        foreach (var edit in _edits.ToList())
        {
            var stamp = edit.Stamp;
            if (stamp is null || stamp == edit.Uploaded || stamp == edit.Failed)
                continue;
            // El editor puede estar escribiéndolo todavía: se espera a que deje de cambiar.
            if (edit.Seen != stamp)
            {
                edit.Seen = stamp;
                continue;
            }

            _askingAboutEdit = true;
            try
            {
                await UploadEditAsync(edit, stamp.Value);
            }
            finally
            {
                _askingAboutEdit = false;
            }

            // La lista de ediciones o la conexión pueden haber cambiado entretanto.
            return;
        }
    }

    private async Task UploadEditAsync(RemoteEdit edit, (DateTime, long) stamp)
    {
        var problem = "";
        await RunOperationAsync($"Subiendo {edit.Name}…", async token =>
        {
            problem = "se ha interrumpido.";
            var exists = true;
            try
            {
                var attributes = await _client!.GetAttributesAsync(edit.Remote, token);
                if ((attributes.Size, attributes.LastWriteTimeUtc) != edit.Server && !await MessageDialog.ConfirmAsync(Owner,
                        $"«{edit.Name}» ha cambiado en el servidor desde que lo abriste. ¿Reemplazarlo por lo que acabas de guardar?", "Reemplazar"))
                {
                    problem = "ha cambiado en el servidor y has elegido no reemplazarlo.";
                    return;
                }
            }
            catch (SftpPathNotFoundException)
            {
                exists = false;
            }

            var plan = new TransferPlan();
            plan.Files.Add(new TransferFile(edit.Local, edit.Remote, stamp.Item2, exists, stamp.Item1));
            var failed = await Task.Run(() => SftpTransfer.UploadAsync(_client!, plan, new TransferProgress(stamp.Item2), token), token);
            if (failed.Count > 0)
            {
                problem = failed[0];
                return;
            }

            problem = "";
            edit.Uploaded = stamp;
            var uploaded = await _client!.GetAttributesAsync(edit.Remote, token);
            edit.Server = (uploaded.Size, uploaded.LastWriteTimeUtc);
            if (FileNames.RemoteParent(edit.Remote) == _folder)
                await OpenFolderAsync(_folder, token, edit.Name);
        });

        if (_ended)
            return;
        if (problem.Length == 0)
        {
            Status.Text = $"{edit.Name} subido a las {DateTime.Now:T}";
            return;
        }

        // No se insiste: se volverá a intentar cuando se guarde otra vez.
        edit.Failed = stamp;
        await MessageDialog.ShowAsync(Owner,
            $"No se ha subido «{edit.Name}»: {problem}\n\nLo que has guardado sigue en:\n{edit.Local}\n\nSe volverá a intentar cuando lo guardes otra vez.");
    }

    /// <summary>Borra las copias ya subidas. Lo que no se haya subido se conserva.</summary>
    /// <param name="keepAll">Conservar también las demás, porque el usuario puede seguir escribiendo en ellas.</param>
    /// <returns>Las rutas de las que quedan.</returns>
    private List<string> EndEdits(bool keepAll)
    {
        _editTimer.Stop();
        var kept = new List<string>();
        foreach (var edit in _edits)
        {
            if (keepAll || edit.HasChanges)
                kept.Add(edit.Local);
            else
                edit.Delete();
        }

        _edits.Clear();
        return kept;
    }

    /// <summary>Copia local de un fichero del servidor.</summary>
    private sealed class RemoteEdit(string remote, string name, string local)
    {
        public string Remote { get; } = remote;
        public string Name { get; } = name;
        public string Local { get; } = local;

        /// <summary>Tamaño y fecha en el servidor de lo último que se bajó o se subió.</summary>
        public (long, DateTime) Server { get; set; }

        /// <summary>Estado de la copia que ya está en el servidor.</summary>
        public (DateTime, long)? Uploaded { get; set; }

        public (DateTime, long)? Seen { get; set; }

        public (DateTime, long)? Failed { get; set; }

        /// <summary><c>null</c> si no existe: algunos editores lo borran un momento al guardar.</summary>
        public (DateTime, long)? Stamp => new FileInfo(Local) is { Exists: true } file ? (file.LastWriteTimeUtc, file.Length) : null;

        public bool HasChanges => Stamp is { } stamp && stamp != Uploaded;

        public void Delete()
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(Local)!, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // El editor puede tenerlo abierto; la carpeta temporal se limpia sola con el tiempo.
            }
        }
    }
}
