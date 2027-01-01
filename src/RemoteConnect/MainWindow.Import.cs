using System.Text;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;
using RemoteConnect.Platform;

namespace RemoteConnect;

/// <summary>Importar conexiones, propias o de otros programas.</summary>
public sealed partial class MainWindow
{
    private static readonly FilePickerFileType ImportableType = new("Conexiones (RemoteConnect, .rdp, mRemoteNG, PuTTY)")
    {
        Patterns = ["*" + CollectionFile.Extension, "*" + RdpFile.Extension, "*.xml", "*.reg"],
    };

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar conexiones", AllowMultiple = true, FileTypeFilter = [ImportableType, FilePickerFileTypes.All],
        });
        await ImportAsync(async () =>
        {
            var contents = new List<(string Name, byte[] Content)>();
            foreach (var file in files)
            {
                using var content = new MemoryStream();
                await using (var stream = await file.OpenReadAsync())
                    await stream.CopyToAsync(content);
                contents.Add((file.Name, content.ToArray()));
            }

            // Los .rdp llevan una sola conexión cada uno: se importan todos a la vez.
            var rdp = contents.FindAll(f => f.Name.EndsWith(RdpFile.Extension, StringComparison.OrdinalIgnoreCase));
            if (rdp.Count > 0)
                await MergeForeignAsync(RdpFile.Read(rdp.Select(f => (f.Name, Decode(f.Content)))));
            foreach (var (_, content) in contents.Except(rdp))
                await ImportFileAsync(content);
        });
    }

    private async void OnImportPutty(object? sender, RoutedEventArgs e) => await ImportAsync(async () =>
    {
        var sessions = LocalSystem.ReadPuttySessions();
        if (sessions.Categories.Count == 0 && sessions.Skipped.Count == 0)
            await MessageDialog.ShowAsync(this, "No hay sesiones guardadas de PuTTY en este equipo.");
        else
            await MergeForeignAsync(sessions);
    });

    private async Task ImportAsync(Func<Task> import)
    {
        try
        {
            await import();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await MessageDialog.ShowAsync(this, $"No se ha podido importar: {ex.Message}");
        }
    }

    private async Task ImportFileAsync(byte[] content)
    {
        var text = Decode(content);
        if (PuttySessions.IsRegistryFile(text))
        {
            await MergeForeignAsync(PuttySessions.ReadRegistryFile(text));
        }
        else if (MRemoteFile.IsMRemoteFile(text))
        {
            if (await ReadProtectedAsync("Fichero de mRemoteNG", password => MRemoteFile.Read(text, password)) is { } foreign)
                await MergeForeignAsync(foreign);
        }
        else if (await ReadProtectedAsync("Colección protegida", password => CollectionFile.Import(content, password)) is { } collection)
        {
            await MergeAsync(collection, "");
        }
    }

    /// <summary>Lee un fichero y, si hace falta, pide su contraseña; <c>null</c> si el usuario cancela.</summary>
    private async Task<T?> ReadProtectedAsync<T>(string title, Func<string?, T> read) where T : class
    {
        try
        {
            return read(null);
        }
        catch (CollectionPasswordException)
        {
            T? result = null;
            await InputDialog.AskPasswordAsync(this, title, "Contraseña del fichero", password =>
            {
                try
                {
                    result = read(password);
                    return null;
                }
                catch (CollectionPasswordException ex)
                {
                    return ex.Message;
                }
            });
            return result;
        }
    }

    private async Task MergeForeignAsync(ForeignCollection foreign)
    {
        string? user = null;
        if (foreign.MissingUsers > 0)
        {
            user = await InputDialog.AskAsync(this, "Usuario de SSH",
                $"Conexiones SSH sin usuario: {foreign.MissingUsers}. ¿Con cuál se entra? Podrás cambiarlo en cada una; si cancelas, no se importan.",
                "root", text => text.Length == 0 || text.Any(char.IsControl) ? "Escribe un usuario." : null);
        }

        var details = new StringBuilder();
        if (user is null && foreign.MissingUsers > 0)
            details.Append($"\n\nSin importar por no tener usuario: {foreign.MissingUsers}.");
        AppendList(details, "No se han podido importar", foreign.Skipped);
        AppendList(details, "Sin su contraseña, que no se ha podido leer", foreign.Unreadable);
        await MergeAsync(foreign.Complete(user), details.ToString());
    }

    private static void AppendList(StringBuilder text, string title, List<string> items)
    {
        const int max = 10;
        if (items.Count == 0)
            return;
        text.Append($"\n\n{title}:\n").AppendJoin('\n', items.Take(max));
        if (items.Count > max)
            text.Append($"\n… y {items.Count - max} más.");
    }

    private async Task MergeAsync(ExportedCollection collection, string details)
    {
        var action = DuplicateAction.KeepBoth;
        var duplicates = CollectionImporter.CountDuplicates(_store, collection.Categories);
        if (duplicates > 0)
        {
            var choice = await MessageDialog.ChooseAsync(this,
                $"Conexiones que ya existen con el mismo nombre y categoría: {duplicates}. ¿Qué quieres hacer con ellas?",
                "Reemplazar", "Conservar ambas", "Omitir", "Cancelar");
            if (choice is not (0 or 1 or 2))
                return;
            action = choice switch { 0 => DuplicateAction.Replace, 1 => DuplicateAction.KeepBoth, _ => DuplicateAction.Skip };
        }

        var known = _store.Credentials.Select(c => c.Id).ToHashSet();
        var result = CollectionImporter.Merge(_store, collection, _vault, action);
        await SaveAsync();
        RefreshTree();
        _ = CheckHostsAsync();
        var message = $"Importación terminada.\n\nNuevas: {result.Added}\nReemplazadas: {result.Replaced}\nOmitidas: {result.Skipped}";
        var incomplete = _store.Credentials.Where(c => !known.Contains(c.Id) && c.ProtectedPassword is null).Select(c => c.Name).ToList();
        if (incomplete.Count > 0)
            message += $"\n\nCredenciales sin contraseña, que puedes poner en «Credenciales…»: {string.Join(", ", incomplete)}.";
        await MessageDialog.ShowAsync(this, message + details);
    }

    /// <summary>Windows guarda los .rdp y los .reg en UTF-16.</summary>
    private static string Decode(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
