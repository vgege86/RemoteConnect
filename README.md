# RemoteConnect

Gestor de conexiones de Escritorio remoto (RDP) para Windows y Linux, en .NET 10. VNC está previsto más adelante.

- Conexiones con descripción, agrupadas por categorías o clientes, y buscador.
- Contraseñas guardadas y cifradas: no se piden en cada conexión.
- Sesiones en pestañas, dentro de la propia ventana, y pantalla completa.
- Resolución adaptativa: el escritorio remoto sigue el tamaño de la ventana.
- Portapapeles, impresoras y unidades o carpetas locales compartidas.
- Importar y exportar una conexión, una categoría o todo.

## Requisitos

| Sistema | Cliente RDP que se usa | Qué instalar |
|---|---|---|
| Windows 10/11 | El control de Escritorio remoto de Windows | Nada |
| Linux (X11, o Wayland con XWayland) | [FreeRDP 3](https://www.freerdp.com) | `sudo apt install freerdp3-x11` o equivalente |

## Compilar y ejecutar

Con el SDK de .NET 10:

```bash
dotnet run --project src/RemoteConnect
```

Ejecutable autónomo, que no necesita .NET instalado (`win-x64` en Windows, `linux-x64` en Linux):

```bash
dotnet publish src/RemoteConnect -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

GitHub Actions publica los dos ejecutables como artefactos de cada compilación.

Cada sistema se compila con su propio cliente RDP. Para comprobar desde Linux que la versión de Windows compila:

```bash
dotnet build src/RemoteConnect -p:TargetPlatformOS=windows --artifacts-path /tmp/rc-windows
```

## Pruebas

```bash
dotnet test tests/RemoteConnect.Core.Tests
```

`tests/RemoteConnect.Windows.Tests` usa el control real de Windows, así que solo funciona allí y no está en la solución.

## Dónde se guardan los datos

En `%APPDATA%\RemoteConnect` (Windows) o `~/.config/RemoteConnect` (Linux). `connections.json` contiene las conexiones
y `connections.json.bak` la versión anterior.

- **Windows:** las contraseñas se cifran con DPAPI, ligadas a tu cuenta de usuario.
- **Linux:** se cifran con AES-256 y una clave guardada en el fichero `key`, que solo puede leer tu usuario. Quien consiga
  los dos ficheros puede descifrarlas: conviene tener el disco cifrado y no copiar `key` a otros sitios.

Las colecciones exportadas (`.rconnect`) sin contraseña no incluyen credenciales, pero sí equipos y usuarios legibles.
Con contraseña van cifradas por completo e incluyen las credenciales.

## Limitaciones conocidas

- En Windows solo se comparten unidades completas; en Linux, cualquier carpeta.
- Los servidores que no admiten cambiar la resolución en caliente (anteriores a Windows 8.1 / 2012 R2) se reconectan al
  cambiar el tamaño de la ventana.
- Si el servidor tiene la directiva «Solicitar siempre la contraseña», la pedirá aunque esté guardada.
