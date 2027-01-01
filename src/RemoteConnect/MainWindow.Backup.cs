using Avalonia.Controls;
using Avalonia.Threading;
using RemoteConnect.Core;
using RemoteConnect.Dialogs;

namespace RemoteConnect;

/// <summary>Copia de seguridad automática: un fichero cifrado como los de «Exportar todo…».</summary>
public sealed partial class MainWindow
{
    /// <summary>Espera desde el último cambio, para no hacer una copia por cada uno.</summary>
    private static readonly TimeSpan BackupDelay = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan BackupRetry = TimeSpan.FromMinutes(5);

    /// <summary>Lo que se espera al salir; si no da tiempo, se hace al volver a abrir.</summary>
    private static readonly TimeSpan BackupCloseTimeout = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _backupTimer = new();
    private bool _backupPending;

    private void InitializeBackup()
    {
        _backupTimer.Tick += async (_, _) => await BackUpAsync();
        Opened += async (_, _) =>
        {
            if (_store.Backup is not { } backup)
                return;
            // Un cambio de la última vez pudo quedarse sin copia.
            var last = await Task.Run(() =>
            {
                try
                {
                    return BackupFolder.GetLast(backup.Folder, Environment.MachineName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            });
            // El nombre de la copia no guarda fracciones de segundo.
            if (last is null || _store.LastSaved > last.Value.AddSeconds(1))
                ScheduleBackup();
        };
        Closed += (_, _) => _backupTimer.Stop();
    }

    private void ScheduleBackup()
    {
        if (_store.Backup is null)
            return;
        _backupPending = true;
        StartBackupTimer(BackupDelay);
    }

    private void StartBackupTimer(TimeSpan delay)
    {
        _backupTimer.Stop();
        _backupTimer.Interval = delay;
        _backupTimer.Start();
    }

    /// <returns>El error, o <c>null</c> si se ha guardado.</returns>
    private async Task<string?> BackUpAsync()
    {
        _backupTimer.Stop();
        if (_store.Backup is null)
            return null;
        _backupPending = false;
        string? error;
        try
        {
            await Task.Run(CreateBackup());
            error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error = ex.Message;
            _backupPending = true;
            StartBackupTimer(BackupRetry);
        }

        BackupButton.IsVisible = error is not null;
        ToolTip.SetTip(BackupButton, error);
        return error;
    }

    /// <summary>Reúne los datos ahora, en el hilo de la interfaz, y devuelve lo que tarda: cifrarlos y guardarlos.</summary>
    /// <exception cref="InvalidDataException">Falta la contraseña de la copia.</exception>
    private Action CreateBackup()
    {
        var backup = _store.Backup!;
        var password = backup.ProtectedPassword is { } stored ? _vault.Unprotect(stored) : null;
        if (password is null)
            throw new InvalidDataException("Falta la contraseña de la copia de seguridad: vuelve a escribirla en «Opciones…».");
        var collection = CollectionFile.Collect(_store.Categories, _store.Credentials, _vault, out _, _store.Commands);
        return () => BackupFolder.Save(backup.Folder, Environment.MachineName, CollectionFile.Encode(collection, password), DateTime.Now);
    }

    private void BackUpBeforeClosing()
    {
        if (!_backupPending || _store.Backup is null)
            return;
        try
        {
            Task.Run(CreateBackup()).Wait(BackupCloseTimeout);
        }
        catch (Exception ex) when (ex is AggregateException or InvalidDataException)
        {
            // Se hará al volver a abrir, y entonces avisará si sigue fallando.
        }
    }

    private async Task SetBackupAsync(OptionsDialog.BackupChoice? choice)
    {
        var previous = _store.Backup;
        var next = choice is null ? null
            : new BackupSettings(choice.Folder, choice.NewPassword is { } password ? _vault.Protect(password) : previous?.ProtectedPassword);
        if (next == previous)
            return;
        _store.Backup = next;
        BackupButton.IsVisible = false;
        await SaveAsync();
        if (next is null)
        {
            _backupPending = false;
            _backupTimer.Stop();
            return;
        }

        // Se hace una ya, para saber si la carpeta sirve.
        var error = await BackUpAsync();
        await MessageDialog.ShowAsync(this, error is null
            ? $"Copia de seguridad guardada en «{next.Folder}». Se hará otra cada vez que cambies algo.\n\nPara recuperarla: «Importar…» → «De un fichero…», con la contraseña de la copia."
            : $"No se ha podido hacer la copia de seguridad; se volverá a intentar.\n\n{error}");
    }
}
