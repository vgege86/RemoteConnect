namespace RemoteConnect.Core.Vnc;

/// <summary>El servidor VNC ha rechazado la conexión o ha enviado algo que no se entiende.</summary>
public class RfbException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>El usuario no ha querido dar la contraseña.</summary>
public sealed class RfbCancelledException() : RfbException("Conexión cancelada.");
