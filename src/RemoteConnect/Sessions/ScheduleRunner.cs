using RemoteConnect.Core;

namespace RemoteConnect.Sessions;

/// <summary>Resultado más reciente de un comando programado en un servidor.</summary>
public sealed class ScheduleStatus
{
    public DateTime? LastRun { get; internal set; }

    /// <summary><c>null</c> si todavía no se sabe.</summary>
    public bool? Failed { get; internal set; }

    /// <summary>Por qué falla, o lo que ha respondido.</summary>
    public string Message { get; internal set; } = "";

    /// <summary>Ha fallado de un modo que repetir solo empeoraría: espera a que el usuario lo compruebe a mano.</summary>
    public bool Paused { get; internal set; }

    public bool IsRunning { get; internal set; }

    /// <summary>No se ha podido llegar al servidor, y se va a repetir antes de darlo por fallo.</summary>
    public bool IsRetrying => NetworkFailures > 0 && Failed != true;

    internal DateTime NextRun { get; set; }

    internal int NetworkFailures { get; set; }
}

/// <summary>Lanza los comandos programados, sin preguntar nunca nada al usuario. Todo en el hilo de la interfaz.</summary>
/// <param name="getSchedules">Los que hay ahora.</param>
/// <param name="prepare">Conexión con su cuenta y su contraseña guardada.</param>
/// <param name="services">Sin preguntas al usuario.</param>
internal sealed class ScheduleRunner(
    Func<IReadOnlyList<ScheduledCommand>> getSchedules, Func<Guid, ConnectionProfile?> find,
    Func<ConnectionProfile, (ConnectionProfile Connection, string? Password)> prepare, SessionServices services)
{
    private const int MaxSimultaneous = 8;
    private const int MaxMessage = 4000;

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    /// <summary>Un corte de red puede ser un momento: se repite antes de avisar.</summary>
    private static readonly TimeSpan NetworkRetry = TimeSpan.FromMinutes(1);

    private readonly Dictionary<(Guid Schedule, Guid Server), ScheduleStatus> _status = [];
    private readonly SemaphoreSlim _slots = new(MaxSimultaneous);
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Algún resultado ha cambiado.</summary>
    public event Action? Changed;

    /// <summary>Algo que iba bien, o no se había comprobado, ha empezado a fallar.</summary>
    public event Action<ScheduledCommand, ConnectionProfile>? Failed;

    /// <summary>Los que fallan ahora mismo.</summary>
    public int FailedCount => Active().Count(a => _status.TryGetValue((a.Schedule.Id, a.Server.Id), out var status) && status.Failed == true);

    public ScheduleStatus? GetStatus(Guid schedule, Guid server) => _status.GetValueOrDefault((schedule, server));

    /// <summary>Lanza lo que ya toque.</summary>
    public void Tick()
    {
        var now = DateTime.UtcNow;
        foreach (var (schedule, server) in Active().ToList())
        {
            var status = GetOrAdd(schedule.Id, server.Id);
            if (!status.IsRunning && !status.Paused && status.NextRun <= now)
                _ = RunAsync(schedule, server, status);
        }
    }

    /// <summary>Lanza uno ya, aunque esté desactivado o en pausa.</summary>
    public void RunNow(ScheduledCommand schedule)
    {
        foreach (var server in schedule.Servers.Select(find).OfType<ConnectionProfile>())
        {
            var status = GetOrAdd(schedule.Id, server.Id);
            if (!status.IsRunning)
                _ = RunAsync(schedule, server, status);
        }
    }

    /// <summary>Olvida los resultados de uno que ha cambiado: ya no dicen nada.</summary>
    public void Reset(Guid schedule)
    {
        foreach (var key in _status.Keys.Where(k => k.Schedule == schedule).ToList())
            _status.Remove(key);
        Changed?.Invoke();
    }

    public void Stop() => _stop.Cancel();

    private IEnumerable<(ScheduledCommand Schedule, ConnectionProfile Server)> Active() =>
        from schedule in getSchedules()
        where schedule.Enabled
        from id in schedule.Servers
        let server = find(id)
        where server is { Protocol: ConnectionProtocol.Ssh }
        select (schedule, server);

    private ScheduleStatus GetOrAdd(Guid schedule, Guid server)
    {
        if (!_status.TryGetValue((schedule, server), out var status))
            _status[(schedule, server)] = status = new ScheduleStatus();
        return status;
    }

    private async Task RunAsync(ScheduledCommand schedule, ConnectionProfile server, ScheduleStatus status)
    {
        status.IsRunning = true;
        Changed?.Invoke();
        bool failed, pause = false, network = false;
        string message;
        try
        {
            await _slots.WaitAsync(_stop.Token);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            cancellation.CancelAfter(Timeout);
            try
            {
                var (connection, password) = prepare(server);
                var result = await RemoteCommand.RunAsync(connection, password, schedule.Text, services, cancellation.Token);
                failed = result.ExitCode is not 0;
                message = result.Output.Trim();
                if (message.Length > MaxMessage)
                    message = message[..MaxMessage] + "…";
                if (failed && message.Length == 0)
                    message = $"Ha terminado con el código {result.ExitCode?.ToString() ?? "desconocido"}, sin decir nada.";
            }
            catch (InvalidDataException ex)
            {
                (failed, pause, message) = (true, true, ex.Message);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SessionException && cancellation.IsCancellationRequested)
            {
                (failed, network, message) = (true, true, $"No ha terminado en {Timeout.TotalMinutes} minutos.");
            }
            catch (SessionException ex)
            {
                network = ex.End.Transient;
                (failed, pause) = (true, !network);
                message = ex.End.Message ?? "El servidor pide un dato que no está guardado, como una contraseña o un código.";
                if (ex.End.Remedy is not null)
                    message += "\n\nAbre una consola en este servidor para confirmar que confías en él.";
            }
            finally
            {
                _slots.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // Se está cerrando la aplicación.
            return;
        }

        if (_stop.IsCancellationRequested)
            return;
        status.IsRunning = false;
        status.LastRun = DateTime.Now;
        status.Message = message;
        status.Paused = pause;
        status.NetworkFailures = network ? status.NetworkFailures + 1 : 0;
        var interval = TimeSpan.FromMinutes(schedule.Interval);
        status.NextRun = DateTime.UtcNow + interval;
        // Puede haberse editado o eliminado mientras tanto.
        var current = GetStatus(schedule.Id, server.Id) == status;
        if (network && status.NetworkFailures == 1 && status.Failed != true)
        {
            status.NextRun = DateTime.UtcNow + (interval < NetworkRetry ? interval : NetworkRetry);
        }
        else
        {
            var isNew = failed && status.Failed != true;
            status.Failed = failed;
            if (isNew && current)
                Failed?.Invoke(schedule, server);
        }

        Changed?.Invoke();
    }
}
