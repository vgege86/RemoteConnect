using System.Net.Sockets;
using Avalonia.Threading;
using RemoteConnect.Core;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RemoteConnect.Sessions;

/// <summary>Abre conexiones SSH: identifica al usuario y comprueba el servidor.</summary>
/// <param name="password"><c>null</c> si no está guardada.</param>
/// <param name="endpoint">Dónde conectar; con un túnel no es la dirección de <paramref name="connection"/>.</param>
internal sealed class SshConnector(ConnectionProfile connection, string? password, SessionServices services, Endpoint endpoint)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Un Windows que prepara el perfil del usuario por primera vez puede tardar bastante en abrir la consola.</summary>
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(30);

    /// <summary>Fallos de red, del servidor o de la clave, que se explican al usuario.</summary>
    public static bool IsExpected(Exception exception) => exception is SshException or SocketException or IOException
        or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException or InvalidDataException
        or NotSupportedException;

    public static bool IsNetworkProblem(Exception exception) => exception is SshConnectionException or SshOperationTimeoutException
        or SocketException or OperationCanceledException;

    /// <summary>Hay que llamarlo en el hilo de la interfaz, porque puede preguntar al usuario.</summary>
    /// <exception cref="SessionException">No se ha podido conectar o el usuario ha cancelado.</exception>
    public Task<SshClient> ConnectAsync(CancellationToken cancellation) => ConnectAsync(info => new SshClient(info), cancellation);

    /// <inheritdoc cref="ConnectAsync(CancellationToken)"/>
    public async Task<T> ConnectAsync<T>(Func<ConnectionInfo, T> create, CancellationToken cancellation)
        where T : BaseClient
    {
        var hostKey = new HostKeyCheck(connection, services.HostKeys);
        T? client = null;
        try
        {
            var authentication = await CreateAuthenticationAsync() ?? throw new SessionException(new SessionEnd(null));
            var info = new ConnectionInfo(endpoint.Host, endpoint.Port, connection.UserName, authentication) { Timeout = ConnectTimeout };
            client = create(info);
            client.KeepAliveInterval = KeepAlive;
            client.HostKeyReceived += (_, e) => e.CanTrust = hostKey.Accept(e.HostKeyName, e.FingerPrintSHA256);
            await Task.Run(() => client.ConnectAsync(cancellation), cancellation);
            info.Timeout = ReplyTimeout;
            return client;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            client?.Dispose();
            throw new SessionException(hostKey.Rejection ?? new SessionEnd(Describe(ex), Unreachable: ex is SshConnectionException,
                Transient: IsNetworkProblem(ex)));
        }
    }

    /// <returns><c>null</c> si el usuario cancela.</returns>
    private async Task<AuthenticationMethod[]?> CreateAuthenticationAsync()
    {
        var user = connection.UserName;
        if (connection.PrivateKeyPath.Length > 0)
        {
            if (await LoadKeyAsync(connection.PrivateKeyPath) is not { } key)
                return null;
            return [new PrivateKeyAuthenticationMethod(user, key), Interactive(null)];
        }

        return [new PasswordAuthenticationMethod(user, password ?? ""), Interactive(password ?? "")];
    }

    private async Task<PrivateKeyFile?> LoadKeyAsync(string path)
    {
        try
        {
            return string.IsNullOrEmpty(password) ? new PrivateKeyFile(path) : new PrivateKeyFile(path, password);
        }
        catch (SshPassPhraseNullOrEmptyException)
        {
            var passphrase = await services.AskSecret(connection.Name, "Contraseña de la clave privada");
            return passphrase is null ? null : new PrivateKeyFile(path, passphrase);
        }
    }

    /// <summary>Preguntas del servidor: la primera suele ser la contraseña; las demás, un código de verificación.</summary>
    private KeyboardInteractiveAuthenticationMethod Interactive(string? answer)
    {
        var method = new KeyboardInteractiveAuthenticationMethod(connection.UserName);
        method.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
            {
                if (!prompt.IsEchoed && answer is not null)
                {
                    prompt.Response = answer;
                    answer = null;
                    continue;
                }

                // Este evento es síncrono y llega en un hilo de SSH.NET.
                prompt.Response = Dispatcher.UIThread.InvokeAsync(() => services.AskSecret(connection.Name, prompt.Request.Trim()))
                    .GetAwaiter().GetResult() ?? "";
            }
        };
        return method;
    }

    private string Describe(Exception exception) => exception switch
    {
        SshAuthenticationException => connection.PrivateKeyPath.Length > 0
            ? "El servidor no acepta el usuario o la clave privada."
            : "El servidor no acepta el usuario o la contraseña.",
        SocketException socket => SessionServices.Describe(socket, connection),
        SshOperationTimeoutException or OperationCanceledException => SessionServices.TimedOut(connection),
        FileNotFoundException or DirectoryNotFoundException => $"No se encuentra la clave privada «{connection.PrivateKeyPath}» en este equipo.",
        _ => $"No se ha podido conectar: {exception.Message}",
    };

    /// <summary>Decide si se confía en el servidor y, si no, prepara lo que se le explica al usuario.</summary>
    private sealed class HostKeyCheck(ConnectionProfile connection, HostKeyStore store)
    {
        public SessionEnd? Rejection { get; private set; }

        public bool Accept(string algorithm, string fingerprint)
        {
            if (!connection.VerifyServer)
                return true;
            HostKeyStatus status;
            try
            {
                status = store.Check(connection.Host, connection.Port, fingerprint);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Rejection = new SessionEnd(ex.Message);
                return false;
            }

            if (status == HostKeyStatus.Trusted)
                return true;

            var details = $"\n\nHuella ({algorithm}):\nSHA256:{fingerprint}";
            void Trust() => store.Trust(connection.Host, connection.Port, fingerprint);
            Rejection = status == HostKeyStatus.Unknown
                ? new SessionEnd("Es la primera vez que te conectas a este servidor. Comprueba que la huella es la suya antes de continuar."
                    + details, new SessionRemedy("Confiar y conectar", Trust))
                : new SessionEnd("La clave del servidor ha cambiado desde la última conexión. Es normal si se ha reinstalado el equipo, "
                    + "pero también podría ser alguien haciéndose pasar por él." + details, new SessionRemedy("Confiar en la nueva clave", Trust));
            return false;
        }
    }
}
