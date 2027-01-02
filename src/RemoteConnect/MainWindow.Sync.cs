using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;

namespace RemoteConnect;

/// <summary>Listas que se mantienen iguales en varios equipos a través de una carpeta.</summary>
public sealed partial class MainWindow
{
    /// <summary>Espera desde el último cambio, para no escribir en la carpeta por cada uno.</summary>
    private static readonly TimeSpan SyncDelay = TimeSpan.FromSeconds(5);

    /// <summary>Cada cuánto se mira si otro equipo ha escrito algo.</summary>
    private static readonly TimeSpan SyncPoll = TimeSpan.FromSeconds(20);

    /// <summary>Lo que se espera al salir; si no da tiempo, se hace al volver a abrir.</summary>
    private static readonly TimeSpan SyncCloseTimeout = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _syncTimer = new() { Interval = SyncPoll };
    private readonly Dictionary<Guid, SyncLink> _syncLinks = [];
    private readonly Dictionary<Guid, SyncStatus> _syncStatus = [];

    /// <summary>Cambios hechos aquí que se han sustituido y el usuario aún no ha visto.</summary>
    private readonly List<(Guid List, SyncReplaced Change)> _lostChanges = [];

    private bool _syncPending = true;
    private bool _syncing;

    private string DataFolderPath => Path.GetDirectoryName(Path.GetFullPath(_settingsPath))!;

    /// <summary>Primero las compartidas: lo que pasa a una de ellas desde la personal no debe desaparecer por el camino.</summary>
    private List<SyncList> OrderedSyncLists => [.. _store.SyncLists.OrderBy(l => l.Everything)];

    private void InitializeSync()
    {
        _syncTimer.Tick += async (_, _) => await SyncAsync(force: false);
        Opened += (_, _) => StartSyncTimer(TimeSpan.FromSeconds(1));
        Closed += (_, _) => _syncTimer.Stop();
    }

    private void ScheduleSync()
    {
        _syncPending = true;
        StartSyncTimer(SyncDelay);
    }

    private void StartSyncTimer(TimeSpan delay)
    {
        _syncTimer.Stop();
        _syncTimer.Interval = delay;
        _syncTimer.Start();
    }

    /// <param name="force">Aunque no se sepa que haya cambios.</param>
    private async Task SyncAsync(bool force)
    {
        if (_syncing || _closing)
            return;
        _syncTimer.Stop();
        _syncing = true;
        var again = false;
        try
        {
            var pending = _syncPending || force;
            _syncPending = false;
            foreach (var list in OrderedSyncLists)
                again |= await SyncListAsync(list.Id, pending, force);
        }
        finally
        {
            _syncing = false;
            _syncPending |= again;
            if (!_closing)
                StartSyncTimer(_syncPending ? SyncDelay : SyncPoll);
        }

        UpdateSyncButton();
    }

    /// <returns>Si queda algo por hacer pronto.</returns>
    private async Task<bool> SyncListAsync(Guid id, bool pending, bool force)
    {
        try
        {
            if (await GetSyncLinkAsync(id) is not { } link)
                return false;
            var isNews = pending;
            string? error = null;
            await Task.Run(() =>
            {
                try
                {
                    isNews |= link.HasNews();
                    if (isNews)
                        link.Read();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    error = ex.Message;
                }
            });
            if (!isNews)
            {
                // También cuando la carpeta vuelve sin novedades: hay que quitar el aviso.
                _syncStatus[id] = new SyncStatus(error, error is null ? DateTime.Now : _syncStatus.GetValueOrDefault(id)?.Last);
                return false;
            }

            if (_closing || !_syncLinks.ContainsKey(id))
                return false;
            // Lo que se está editando se guardaría después encima de lo que llegase.
            if (!force && (_notesTimer.IsEnabled || OwnedWindows.Count > 0 || _detached.Exists(w => w.OwnedWindows.Count > 0)))
                return true;

            var again = ApplySync(link, out var save);
            await save;
            // Si no, al volver a abrir parecería que el usuario ha deshecho los cambios.
            if (!_isSaved)
                throw new IOException("No se han podido guardar las conexiones en este equipo.");
            await Task.Run(link.Save);
            if (link.Unreadable.Count > 0)
                error ??= $"No se ha podido leer {string.Join(", ", link.Unreadable)}; puede que aún se esté copiando.";
            _syncStatus[id] = new SyncStatus(error, error is null ? DateTime.Now : _syncStatus.GetValueOrDefault(id)?.Last);
            return again;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _syncStatus[id] = new SyncStatus(ex.Message, _syncStatus.GetValueOrDefault(id)?.Last);
            return false;
        }
    }

    private bool ApplySync(SyncLink link, out Task save)
    {
        SaveNotes();
        var result = link.Apply(_store, _vault, DateTime.UtcNow);
        save = Task.CompletedTask;
        if (result.StoreChanged)
        {
            save = SaveAsync(sync: false);
            RefreshTree();
            ShowDetails();
            _ = CheckHostsAsync();
        }

        foreach (var lost in result.Lost)
            _lostChanges.Add((link.Id, lost));
        return result.Again;
    }

    private async Task<SyncLink?> GetSyncLinkAsync(Guid id)
    {
        if (_syncLinks.TryGetValue(id, out var link))
            return link;
        if (_store.SyncLists.Find(l => l.Id == id) is not { } list)
            return null;
        var password = list.ProtectedPassword is { } stored ? _vault.Unprotect(stored) : null;
        if (password is null)
            throw new InvalidDataException("Falta la contraseña de la lista: vuelve a unirte a ella.");
        var opened = await Task.Run(() => SyncLink.Open(list, password, DataFolderPath, Environment.MachineName));
        return _syncLinks[id] = opened;
    }

    private void UpdateSyncButton()
    {
        var errors = _store.SyncLists.Select(l => (l.Name, _syncStatus.GetValueOrDefault(l.Id)?.Error)).Where(e => e.Error is not null).ToList();
        SyncButton.IsVisible = errors.Count > 0;
        ToolTip.SetTip(SyncButton, string.Join('\n', errors.Select(e => $"{e.Name}: {e.Error}")));
        LostButton.IsVisible = _lostChanges.Count > 0;
        ToolTip.SetTip(LostButton, string.Join('\n', _lostChanges.Select(
            l => $"«{l.Change.Entry.Name}»: otro equipo ({l.Change.Winner}) lo cambió a la vez y se ha quedado su versión.")));
    }

    private void SyncBeforeClosing()
    {
        if (!_syncPending || _syncing || !_isSaved)
            return;
        // Si no da tiempo no se pierde nada: los cambios se notarán al volver a abrir.
        var deadline = DateTime.UtcNow + SyncCloseTimeout;
        foreach (var list in OrderedSyncLists)
        {
            if (!_syncLinks.TryGetValue(list.Id, out var link))
                continue;
            try
            {
                if (!Task.Run(link.Read).Wait(Remaining()))
                    return;
                if (link.Apply(_store, _vault, DateTime.UtcNow).StoreChanged)
                    _store.Save();
                if (!Task.Run(link.Save).Wait(Remaining()))
                    return;
            }
            catch (Exception ex) when (ex is AggregateException or IOException or UnauthorizedAccessException)
            {
            }
        }

        TimeSpan Remaining() => deadline - DateTime.UtcNow is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    // ---- Diálogos ----

    private async void OnSync(object? sender, RoutedEventArgs e)
    {
        await new SyncDialog(
            () => [.. _store.SyncLists.Select(l => new SyncDialog.Item(l, _syncStatus.GetValueOrDefault(l.Id), _store.Categories.Count(c => l.Categories.Contains(c.Id))))],
            CreateSyncListAsync, JoinSyncListAsync, RecoverAsync, LeaveSyncListAsync, async () =>
            {
                await WaitForSyncAsync();
                await SyncAsync(force: true);
            }).ShowDialog(this);
        UpdateSyncButton();
    }

    private async void OnLostChanges(object? sender, RoutedEventArgs e)
    {
        foreach (var list in _lostChanges.Select(l => l.List).Distinct().ToList())
            await RecoverAsync(this, list);
        _lostChanges.Clear();
        UpdateSyncButton();
    }

    /// <summary>Lo que se hace a mano no debe cruzarse con lo que esté en marcha.</summary>
    private async Task WaitForSyncAsync()
    {
        while (_syncing)
            await Task.Delay(50);
    }

    private async Task CreateSyncListAsync(Window owner)
    {
        var dialog = new CreateSyncDialog([.. _store.Categories.Where(c => GetSharedList(c) is null)], _store.SyncLists.Exists(l => l.Everything));
        if (await dialog.ShowDialog<CreateSyncDialog.Result?>(owner) is not var (list, password))
            return;
        await AddSyncListAsync(list with { ProtectedPassword = _vault.Protect(password) }, password, restart: true);
        await MessageDialog.ShowAsync(owner,
            $"Lista creada en «{list.Folder}».\n\nEn los demás equipos: «Herramientas» → «Sincronización…» → «Unirse a una…», con esa carpeta y su contraseña."
            + (list.Everything ? "" : "\n\nPara compartir otra categoría, pulsa en ella con el botón derecho → «Compartir…»."));
    }

    private async Task JoinSyncListAsync(Window owner)
    {
        if (await new JoinSyncDialog().ShowDialog<CreateSyncDialog.Result?>(owner) is not var (list, password))
            return;
        var known = _store.SyncLists.Find(l => l.Id == list.Id);
        if (known is null && list.Everything)
        {
            if (_store.SyncLists.Find(l => l.Everything) is { } other)
            {
                await MessageDialog.ShowAsync(owner, $"Este equipo ya usa «{other.Name}». Solo puede haber una lista con todo.");
                return;
            }

            if (_store.Categories.Count > 0 && !await MessageDialog.ConfirmAsync(owner,
                    "Las conexiones, credenciales y comandos de este equipo se juntarán con los de la lista y llegarán a los demás equipos que la usen.", "Juntar"))
                return;
        }

        // Si ya la usaba, ha cambiado de sitio o se ha vuelto a escribir su contraseña.
        if (known is not null)
            list = list with { Device = known.Device, Categories = known.Categories };
        await AddSyncListAsync(list with { ProtectedPassword = _vault.Protect(password) }, password, restart: known?.ProtectedPassword is null);
    }

    private async Task AddSyncListAsync(SyncList list, string password, bool restart)
    {
        try
        {
            var link = await Task.Run(() => SyncLink.Open(list, password, DataFolderPath, Environment.MachineName, restart));
            await WaitForSyncAsync();
            if (_syncLinks.Remove(list.Id, out var previous))
                previous.Dispose();
            _syncLinks[list.Id] = link;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Se volverá a intentar en la próxima sincronización.
            _syncStatus[list.Id] = new SyncStatus(ex.Message, null);
        }

        var index = _store.SyncLists.FindIndex(l => l.Id == list.Id);
        if (index >= 0)
            _store.SyncLists[index] = list;
        else
            _store.SyncLists.Add(list);
        await SaveAsync();
        await SyncAsync(force: true);
        RefreshTree();
    }

    private async Task LeaveSyncListAsync(Window owner, Guid id)
    {
        var list = _store.SyncLists.Find(l => l.Id == id)!;
        var categories = _store.Categories.Where(c => list.Categories.Contains(c.Id)).ToList();
        var remove = false;
        if (list.Everything || categories.Count == 0)
        {
            if (!await MessageDialog.ConfirmAsync(owner,
                    $"¿Dejar de usar «{list.Name}» en este equipo? Lo que tienes se queda; los cambios dejarán de ir y venir. Los demás equipos no lo notan.", "Dejar de usar"))
                return;
        }
        else
        {
            var choice = await MessageDialog.ChooseAsync(owner,
                $"¿Dejar de usar «{list.Name}» en este equipo? Los demás no lo notan.\n\nSus categorías aquí: {string.Join(", ", categories.Select(c => c.Name))}.",
                "Conservarlas", "Quitarlas de este equipo", "Cancelar");
            if (choice is not (0 or 1))
                return;
            remove = choice == 1;
        }

        await WaitForSyncAsync();
        if (_syncLinks.Remove(id, out var link))
            link.Dispose();
        _syncStatus.Remove(id);
        _lostChanges.RemoveAll(l => l.List == id);
        _store.SyncLists.RemoveAll(l => l.Id == id);
        if (remove)
        {
            var credentials = categories.SelectMany(c => c.Connections).SelectMany(c => new[] { c.CredentialId, c.GatewayCredentialId }).ToHashSet();
            _store.Categories.RemoveAll(categories.Contains);
            _store.Credentials.RemoveAll(c => credentials.Contains(c.Id) && !_store.GetCredentialUsers(c.Id).Any());
        }

        try
        {
            File.Delete(SyncLink.GetStatePath(DataFolderPath, id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Va cifrado y no molesta: al volver a unirse se empieza de cero.
        }

        await SaveAsync();
        RefreshTree();
    }

    private async Task RecoverAsync(Window owner, Guid id)
    {
        await WaitForSyncAsync();
        if (!_syncLinks.TryGetValue(id, out var link))
        {
            await MessageDialog.ShowAsync(owner, _syncStatus.GetValueOrDefault(id)?.Error ?? "La lista aún no se ha abierto.");
            return;
        }

        var name = _store.SyncLists.Find(l => l.Id == id)!.Name;
        await new RecoverDialog(name, () => link.Document, async entry =>
        {
            await WaitForSyncAsync();
            if (!link.Restore(_store, _vault, entry))
                return false;
            await SaveAsync();
            RefreshTree();
            ShowDetails();
            await SyncAsync(force: true);
            return true;
        }).ShowDialog(owner);
    }

    // ---- Categorías compartidas ----

    private SyncList? GetSharedList(Category category) => _store.SyncLists.Find(l => !l.Everything && l.Categories.Contains(category.Id));

    private async void OnShareCategory(object? sender, RoutedEventArgs e)
    {
        var category = Node<CategoryNode>(sender).Category;
        var lists = _store.SyncLists.FindAll(l => !l.Everything);
        if (lists.Count == 0)
        {
            await MessageDialog.ShowAsync(this, "Para compartir categorías con otras personas, crea antes una lista en «Herramientas» → «Sincronización…».");
            return;
        }

        var current = GetSharedList(category);
        if (await new ShareDialog(category.Name, lists, current).ShowDialog<ShareDialog.Result?>(this) is not { } result || result.List?.Id == current?.Id)
            return;
        var warning = new StringBuilder();
        if (current is not null)
            warning.Append($"«{category.Name}» desaparecerá para los demás que usan «{current.Name}».");
        if (result.List is { } next)
        {
            var outside = category.Connections.Where(c => c.TunnelId is { } id && _store.Categories.Find(o => o.Connections.Exists(p => p.Id == id)) is { } other
                && other != category && !next.Categories.Contains(other.Id)).Select(c => c.Name).ToList();
            if (outside.Count > 0)
                warning.Append($"\n\nEstas conexiones pasan por un túnel de otra categoría que no está en la lista, y a los demás no les funcionarán: {string.Join(", ", outside)}.");
            if (_store.SyncLists.Exists(l => l.Everything))
                warning.Append($"\n\nEn tus otros equipos solo se verá si también usan «{next.Name}».");
        }

        if (warning.Length > 0 && !await MessageDialog.ConfirmAsync(this, warning.ToString().Trim(), "Continuar"))
            return;
        await WaitForSyncAsync();
        for (var i = 0; i < _store.SyncLists.Count; i++)
        {
            var list = _store.SyncLists[i];
            if (list.Id == result.List?.Id)
                _store.SyncLists[i] = list with { Categories = [.. list.Categories, category.Id] };
            else if (list.Categories.Contains(category.Id))
                _store.SyncLists[i] = list with { Categories = [.. list.Categories.Where(id => id != category.Id)] };
        }

        await SaveAsync();
        RefreshTree();
    }

    /// <summary>Para avisar antes de borrar: el cambio no se queda en este equipo.</summary>
    private string DescribeSyncedDeletion(Category category)
    {
        if (GetSharedList(category) is { } shared)
            return $"\n\nTambién se eliminará para los demás que usan «{shared.Name}». Se puede recuperar durante {SyncEngine.KeepDays} días en «Sincronización…».";
        return _store.SyncLists.Find(l => l.Everything) is { } mine
            ? $"\n\nTambién se eliminará en los demás equipos que usan «{mine.Name}». Se puede recuperar durante {SyncEngine.KeepDays} días en «Sincronización…»."
            : "";
    }
}
