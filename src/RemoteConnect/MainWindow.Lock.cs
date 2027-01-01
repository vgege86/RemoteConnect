using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RemoteConnect.Dialogs;
using RemoteConnect.Platform;
using RemoteConnect.Sessions;

namespace RemoteConnect;

/// <summary>
/// Bloqueo de la ventana con las sesiones en marcha. Oculta todo hasta que se escribe la contraseña maestra; no
/// descarga las claves de la memoria, porque las sesiones abiertas las siguen necesitando.
/// </summary>
public sealed partial class MainWindow
{
    private UnlockPanel? _unlock;

    internal bool IsLocked => LockArea.IsVisible;

    private void InitializeLock()
    {
        LockButton.IsVisible = _vault.HasMasterPassword;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) =>
        {
            if (_settings.AutoLockMinutes > 0 && LocalSystem.GetIdleTime() >= TimeSpan.FromMinutes(_settings.AutoLockMinutes))
                Lock();
        };
        Opened += (_, _) => timer.Start();
        Closed += (_, _) => timer.Stop();
        // El equipo remoto pudo quedarse con el teclado: se recupera cuando el usuario vuelve a la ventana.
        Activated += (_, _) => FocusUnlock();
        LockArea.PointerPressed += (_, _) => FocusUnlock();
    }

    private void OnLock(object? sender, RoutedEventArgs e) => Lock();

    internal void Lock()
    {
        if (IsLocked || !_vault.HasMasterPassword)
            return;
        SaveNotes();
        // Un diálogo abierto podría dejar a la vista una contraseña.
        foreach (var dialog in OwnedWindows.Concat(_detached.SelectMany(w => w.OwnedWindows)).ToList())
            CloseWithChildren(dialog);
        foreach (var window in _detached)
            window.IsLocked = true;

        _unlock = new UnlockPanel(_vault, "Desbloquear") { Width = 380, VerticalAlignment = VerticalAlignment.Center };
        _unlock.Unlocked += Unlock;
        LockArea.Child = _unlock;
        LockArea.Background = Brushes.Transparent;
        Main.IsVisible = false;
        LockArea.IsVisible = true;
        if (IsActive)
            FocusUnlock();
    }

    private void Unlock()
    {
        LockArea.IsVisible = false;
        LockArea.Child = _unlock = null;
        Main.IsVisible = true;
        foreach (var window in _detached)
            window.IsLocked = false;
        // Cuando la sesión vuelva a estar a la vista.
        DispatcherTimer.RunOnce(() => (Tabs.SelectedItem as SessionTab)?.Focus(), TimeSpan.FromMilliseconds(400));
        _ = CheckHostsAsync();
    }

    private void FocusUnlock()
    {
        if (_unlock is null)
            return;
        LocalSystem.TakeKeyboardFocus(this);
        _unlock.FocusPassword();
    }

    private static void CloseWithChildren(Window window)
    {
        foreach (var child in window.OwnedWindows.ToList())
            CloseWithChildren(child);
        window.Close();
    }
}
