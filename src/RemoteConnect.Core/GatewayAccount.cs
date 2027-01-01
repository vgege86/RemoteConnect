namespace RemoteConnect.Core;

/// <summary>Cuenta con la que entrar en la puerta de enlace de Escritorio remoto, en claro.</summary>
public sealed record GatewayAccount(string UserName, string Password);
