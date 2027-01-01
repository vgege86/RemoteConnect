using Avalonia.Controls;
using Avalonia.Threading;
using RemoteConnect.Core;

namespace RemoteConnect;

/// <summary>Qué equipos de la lista responden.</summary>
public sealed partial class MainWindow
{
    private const int MaxSimultaneousChecks = 16;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(3);

    private readonly Dictionary<(ConnectionProtocol, string, int, Guid?, bool), HostStatus> _status = [];
    private bool _checkingHosts;

    private void InitializeStatus()
    {
        var timer = new DispatcherTimer { Interval = CheckInterval };
        timer.Tick += async (_, _) =>
        {
            if (WindowState != WindowState.Minimized && !IsLocked)
                await CheckHostsAsync();
        };
        Opened += async (_, _) =>
        {
            timer.Start();
            await CheckHostsAsync();
        };
        Closed += (_, _) => timer.Stop();
    }

    private static (ConnectionProtocol, string, int, Guid?, bool) StatusKey(ConnectionProfile connection) =>
        (connection.Protocol, connection.Host.ToLowerInvariant(), connection.Port, connection.TunnelId, connection.UsesGateway);

    private HostStatus GetStatus(ConnectionProfile connection) => _status.GetValueOrDefault(StatusKey(connection));

    private async Task CheckHostsAsync()
    {
        if (!_settings.CheckHosts)
        {
            _status.Clear();
            ShowStatus();
            return;
        }

        if (_checkingHosts)
            return;
        _checkingHosts = true;
        try
        {
            using var slots = new SemaphoreSlim(MaxSimultaneousChecks);
            await Task.WhenAll(_store.Categories.SelectMany(c => c.Connections).DistinctBy(StatusKey).ToList().Select(async connection =>
            {
                await slots.WaitAsync();
                try
                {
                    _status[StatusKey(connection)] = await HostProbe.CheckAsync(connection);
                    ShowStatus();
                }
                finally
                {
                    slots.Release();
                }
            }));
        }
        finally
        {
            _checkingHosts = false;
        }
    }

    private void ShowStatus()
    {
        foreach (var node in ((IEnumerable<GroupNode>)Tree.ItemsSource!).SelectMany(g => g.Connections))
        {
            if (GetStatus(node.Connection) is var status && status != node.Status)
                node.Status = status;
        }
    }
}
