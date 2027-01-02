# RemoteConnect

Gestor de conexiones de Escritorio remoto (RDP), VNC, consola SSH y páginas de administración para Windows y Linux, en .NET 10.

- Conexiones con descripción y notas, agrupadas por categorías o clientes, y buscador.
- Favoritos y recientes, abrir de una vez todas las conexiones de un cliente y varias consolas del mismo servidor.
- Encender equipos por red (Wake-on-LAN).
- Contraseñas guardadas y cifradas: no se piden en cada conexión.
- Credenciales compartidas: una cuenta para todas las máquinas de un cliente, que se cambia una sola vez.
- Contraseña maestra opcional, con bloqueo automático si no se usa el equipo.
- Sesiones en pestañas, dentro de la propia ventana, pantalla completa y pantalla dividida, con dos o cuatro a la vez.
- Resolución adaptativa: el escritorio remoto sigue el tamaño de la ventana.
- RDP: portapapeles, impresoras y unidades o carpetas locales compartidas.
- VNC: portapapeles de texto y modo «solo ver».
- Túneles SSH para llegar a equipos de otra red sin abrir puertos.
- SSH: contraseña, clave privada o código de verificación, y comprobación de la identidad del servidor.
- Consola con búsqueda, grabación en un fichero, letra y colores a elegir, y reconexión automática.
- Ficheros de los servidores SSH (SFTP): enviar, descargar, renombrar, eliminar y editar, también carpetas enteras.
- Páginas web de routers, NAS y otros equipos, también por un túnel SSH.
- Importar y exportar una conexión, una categoría o todo, e importar de Escritorio remoto (`.rdp`), mRemoteNG y PuTTY.
- La lista muestra qué equipos responden.
- Comandos SSH guardados, para una consola o para varios servidores a la vez, y programados, con aviso si fallan.
- Registro de accesos por cliente, que se puede abrir en Excel.
- RDP a través de una puerta de enlace de Escritorio remoto (RD Gateway).
- Sesiones en su propia ventana, para usar varias pantallas.
- Sincronización cifrada entre tus equipos, y listas compartidas con otras personas, a través de una carpeta.
- Copia de seguridad automática y cifrada.

## Instalar

En la [página de versiones](https://github.com/vgege86/RemoteConnect/releases/latest):

| Sistema | Fichero | Cómo |
|---|---|---|
| Windows | `RemoteConnect-…-setup.exe` | Se instala solo para tu usuario, sin permisos de administrador |
| Debian 12 / Ubuntu 22.04 o posterior | `remoteconnect_…_amd64.deb` | `sudo apt install ./remoteconnect_…_amd64.deb` |
| Portable | `…-win-x64.zip` o `…-linux-x64.tar.gz` | Descomprimir y ejecutar |

El instalador no está firmado: Windows SmartScreen puede avisar la primera vez («Más información» → «Ejecutar de todas
formas»); véase la [política de firma](CODE_SIGNING.md). Para actualizar se instala encima; las conexiones se conservan, también al desinstalar.

Al abrirse, la aplicación pregunta a GitHub cuál es la última versión y, si hay una más nueva, lo indica en la barra. No
envía datos tuyos ni descarga nada por su cuenta.

### Modo portable

Si junto al programa está la carpeta `RemoteConnect-datos`, que viene en la versión portable, las conexiones se guardan en
ella y se pueden llevar en un USB entre equipos, también entre Windows y Linux. Las contraseñas dependen
solo de la contraseña maestra, que en este modo es obligatoria. Si se borra la carpeta, el programa usa los datos de tu usuario.

- Para traer las conexiones de una versión instalada: «Exportar todo…» con contraseña y, en la portable, «Importar…».
- Para actualizar, se reemplaza el programa y se conserva la carpeta.
- Las claves SSH y las carpetas compartidas se guardan como rutas, que pueden cambiar de un equipo a otro.
- En cada equipo pueden quedar los certificados RDP aceptados y algunos ficheros temporales del programa, pero no tus
  conexiones ni tus contraseñas.

## Requisitos

VNC y SSH no necesitan nada. Para RDP:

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

GitHub Actions crea los instaladores en cada compilación y los guarda como artefactos.

### Publicar una versión

1. Subir el número en `Directory.Build.props` y llevarlo a `main`.
2. En GitHub, Actions → build → «Run workflow», con la rama `main`.

Eso crea la etiqueta y la versión con todos los ficheros. Las aplicaciones instaladas avisarán la próxima vez que se abran.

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

En `%APPDATA%\RemoteConnect` (Windows) o `~/.config/RemoteConnect` (Linux), salvo en [modo portable](#modo-portable). `connections.json` contiene las conexiones
y `connections.json.bak` la versión anterior; `known_hosts.json`, los servidores SSH en los que confías, y
`recent.json`, las últimas conexiones abiertas; `access.jsonl`, el registro de accesos, y `settings.json`, las opciones.

- **Windows:** las contraseñas se cifran con DPAPI, ligadas a tu cuenta de usuario.
- **Linux:** se cifran con AES-256 y una clave guardada en el fichero `key`, que solo puede leer tu usuario. Quien consiga
  los dos ficheros puede descifrarlas: conviene tener el disco cifrado y no copiar `key` a otros sitios, o poner
  una contraseña maestra.

Con **contraseña maestra** (opcional) las contraseñas se cifran además con ella (PBKDF2-SHA256 y AES-256), y sin ella no se
pueden leer ni con los ficheros. Se pide al abrir la aplicación. Si se olvida no se puede recuperar: se entra borrando las
contraseñas guardadas, y se conservan las conexiones. Los nombres, equipos y usuarios de `connections.json` siguen siendo
legibles.

Con contraseña maestra, la aplicación se bloquea a los 15 minutos sin usar el equipo, o con el botón «Bloquear»; el tiempo se
cambia en «Opciones…». Las sesiones abiertas siguen conectadas. El bloqueo protege de quien pase por delante de la pantalla,
no de un programa que pueda leer la memoria del equipo.

Las colecciones exportadas (`.rconnect`) sin contraseña no incluyen credenciales, pero sí equipos y usuarios legibles.
Con contraseña van cifradas por completo e incluyen las credenciales.

## Importar de otros programas

«Importar…» → «De un fichero…» reconoce el formato. Las contraseñas solo se pueden traer de mRemoteNG.

| Programa | Fichero | Qué se importa |
|---|---|---|
| Escritorio remoto | `.rdp`, uno o varios | Equipo, puerto, usuario, puerta de enlace, portapapeles, impresoras y unidades |
| mRemoteNG | `confCons.xml`, en `%APPDATA%\mRemoteNG` | RDP, VNC, SSH y web con sus carpetas, valores heredados, puertas de enlace y contraseñas (versión 1.75 o posterior) |
| PuTTY | Las sesiones de este equipo, o un `.reg` exportado del Registro | Sesiones SSH y su clave privada |

## Qué equipos responden

El punto de cada conexión es verde si el equipo responde y gris si no; sin punto, no se sabe. Se comprueba al abrir, cada tres
minutos y con F5 en la lista. RDP y las web se comprueban en su puerto. SSH y VNC, solo con un ping, porque abrir su puerto sin
identificarse puede contar como intento fallido y acabar en un bloqueo; si el ping no llega, no se muestra nada. Lo que
está tras un túnel o una puerta de enlace no se comprueba. Se puede quitar en «Opciones…».

## Notas

Al seleccionar una conexión aparece debajo de la lista un cuadro de notas, que se guardan solas mientras escribes; también
están al editarla, y el buscador las tiene en cuenta. No van cifradas, ni siquiera con contraseña maestra, y se incluyen al
exportar: las contraseñas, en su campo.

## Credenciales compartidas

En «Credenciales…» se guardan cuentas que pueden usar varias conexiones; se eligen al editar cada una o, para un cliente
entero, con «Usar una credencial en todas…» en el menú de su categoría. Al exportar se incluyen las que hagan falta (la
contraseña, solo si el fichero va cifrado). Al importar nunca se enlazan con una tuya que tenga el mismo nombre, salvo que
la contraseña también coincida.

## Consola SSH

Ctrl+Mayús+C copia y Ctrl+Mayús+V pega. El botón derecho copia la selección o, si no la hay, pega. La primera vez se
muestra la huella del servidor para confirmarla; si después cambia, la conexión se detiene y avisa.

El botón «Consola» reúne lo demás:

- **Buscar** (Ctrl+Mayús+F) empieza por lo último; Intro va hacia atrás, y Mayús+Intro, hacia delante.
- **Guardar el texto** escribe en un fichero lo que conserva la consola, y **Grabar** añade lo que salga desde ese momento,
  sin colores y sin lo que dibujan los programas a pantalla completa. Ojo: incluye lo que muestren los comandos, también si
  son datos delicados.
- **Letra** (Ctrl y +, Ctrl y -, Ctrl y 0, o Ctrl y la rueda) y **colores** valen para todas las consolas.

Si se corta la red, la consola conserva su texto y se vuelve a conectar sola durante unos diez minutos; los programas que
estuvieran en marcha en ella se pierden, salvo que uses `tmux` o `screen`. No lo hace si hubo que escribir una contraseña o un
código, ni si el servidor cierra la sesión. Se puede quitar en «Opciones…».

## Conexiones web

Con el tipo «Página web» se guarda la dirección completa (`https://192.168.1.1`, con su puerto y su ruta si hacen falta), y al
conectar se abre en tu navegador. El usuario y la contraseña no se escriben solos: se copian con los botones de la ficha o del
menú. La contraseña se borra del portapapeles a los 30 segundos, y se pide a los historiales de Windows y de KDE que no la
guarden.

Si pasa por un túnel SSH, se abre una pestaña que mantiene el túnel, y el navegador usa una dirección `127.x.x.x`: puede avisar
de que el certificado no coincide, y algunas páginas que redirigen a su propio nombre no funcionan así.

## Ficheros por SFTP

En una conexión SSH, el botón «Ficheros» abre un explorador de los ficheros del servidor, con la misma cuenta y el mismo
túnel. Se envían y descargan ficheros y carpetas, también arrastrándolos a la lista; antes de reemplazar algo, pregunta.
Al enviar sobre un fichero que ya existe se conservan su dueño y sus permisos, pero si la copia se corta queda incompleto.
Los enlaces a carpetas que haya dentro de otra no se copian, y al eliminar un enlace no se toca el original.

«Editar» (F4) abre un fichero de hasta 20 MB en un editor de texto de este equipo y lo sube cada vez que lo guardas, mientras la
pestaña siga abierta. Si entretanto ha cambiado en el servidor, pregunta antes de reemplazarlo. La copia está en una carpeta
temporal; si algo no se ha podido subir, se conserva y se dice dónde. El editor se elige en «Opciones…».

## Túneles SSH

Cualquier conexión puede pasar por una conexión SSH guardada, elegida en «Túnel SSH»: el equipo solo tiene que ser
accesible desde ese servidor, y el tráfico va cifrado hasta él. Se pueden encadenar varios. El nombre o la IP del equipo
los resuelve el servidor SSH, así que `localhost` es el propio servidor. El túnel escucha en una dirección `127.x.x.x`
mientras dura la sesión; otros usuarios con sesión en tu mismo equipo podrían usarlo.

## Puerta de enlace de Escritorio remoto

En una conexión RDP se puede indicar la puerta de enlace (RD Gateway) del cliente, con la misma cuenta del equipo o con una
credencial compartida. El tráfico va por HTTPS hasta la puerta, y el nombre del equipo lo resuelve ella. Una conexión usa
una puerta de enlace o un túnel SSH, no los dos.

## Comandos SSH

El botón «Comandos» de una consola muestra los comandos guardados; al elegir uno se ejecuta en ella sin preguntar. Para
varios servidores a la vez, «Ejecutar un comando (SSH)…» en el menú de una categoría, o «Ejecutar un comando…» en el de una
conexión: se marcan los servidores y se ve lo que responde cada uno. Ahí los comandos no pueden preguntar nada, así que
`sudo` solo sirve si no pide contraseña, y hay que haber confirmado antes la identidad del servidor abriendo su consola.
«Detener» corta la conexión, pero algunos programas pueden seguir en marcha en el servidor.

Los comandos se guardan sin cifrar y se incluyen en «Exportar todo…» y en la copia de seguridad.

### Comandos programados

En «Herramientas» → «Comandos programados…» se crean comandos que se lanzan cada cierto tiempo en los servidores marcados,
mientras RemoteConnect esté abierto, también si está bloqueado. Si uno termina con un código distinto de 0, sale «Fallos» en la
barra y un aviso del sistema, una sola vez hasta que se arregle. Hay ejemplos: disco casi lleno, servicio parado, copia antigua
y reinicio pendiente.

- Solo usan contraseñas guardadas, y la identidad del servidor tiene que estar confirmada.
- Un corte de red se comprueba otra vez al minuto antes de avisar.
- Si el servidor rechaza la cuenta, se dejan de lanzar en él hasta «Comprobar ahora», para no bloquearla.
- No se incluyen al exportar ni en la copia de seguridad.

## Registro de accesos

«Herramientas» → «Registro de accesos…» muestra cuándo se ha abierto cada sesión y cuánto ha durado, por cliente y por periodo,
con totales en los que las sesiones simultáneas cuentan una vez. «Exportar a Excel…» guarda lo que se ve en un fichero CSV. De
las páginas web sin túnel solo se sabe cuándo se abrieron, y «sin final» es una sesión que estaba abierta cuando la aplicación
se cerró de golpe. Se guarda sin cifrar y solo en este equipo; se puede quitar en «Opciones…».

## Pantalla dividida

«Dividir» muestra dos o cuatro sesiones a la vez. Se trabaja en la que tiene el título resaltado, y se cambia pulsando en otra
o en su pestaña; una pestaña que no esté a la vista ocupa el sitio de la resaltada. Los bordes entre ellas se pueden arrastrar.
En Linux, el primer clic en un escritorio remoto solo lo elige.

## Sesiones en otra ventana

«Sacar a otra ventana» lleva la pestaña a una ventana propia, sin cortar la sesión y en otra pantalla si la hay. «Volver a
la ventana principal» la devuelve; cerrar esa ventana cierra la sesión. El bloqueo también las tapa.

## Copia de seguridad

En «Opciones…» se elige una carpeta (otro disco, la red, una que se sincronice) y una contraseña. Tras cada cambio se guarda
en ella un fichero cifrado con las conexiones, las credenciales que usan y los comandos. Se conservan las 10 últimas copias y una por
día de los 30 últimos días con cambios. Si no se puede guardar, aparece «Sin copia de seguridad» en la barra y se vuelve a
intentar. Las opciones, los comandos programados, el registro de accesos, la contraseña maestra y los servidores SSH confirmados no se incluyen.

Para recuperarla, «Importar…» → «De un fichero…» con la contraseña de la copia. La contraseña queda guardada en este equipo
como las demás, pero apúntala en otro sitio: si pierdes el equipo, sin ella la copia no sirve.

Una copia no es lo mismo que sincronizar: guarda cómo estaba todo en cada momento. Se pueden usar las dos cosas.

## Sincronización

«Herramientas» → «Sincronización…». Una lista mantiene iguales las conexiones de varios equipos a través de una carpeta que todos
vean: OneDrive, Dropbox, Syncthing, una unidad de red… No hace falta ningún servidor. Un equipo la crea y los demás se unen con la
carpeta y su contraseña. Hay dos clases, y se pueden usar a la vez:

- **Para tus equipos:** todas las conexiones, credenciales y comandos, con las contraseñas guardadas si se quiere. Solo una por equipo.
- **Para compartir con otras personas:** solo las categorías que elijas (botón derecho → «Compartir…») y las credenciales que usan. Si
  no se dice otra cosa, va sin contraseñas y cada persona pone las suyas. Lo que se comparte sale de la lista de tus equipos: para
  verlo en otro tuyo, une también ese a la lista compartida.

Los cambios se envían a los pocos segundos y los de los demás se miran cada 20. Sin conexión con la carpeta se trabaja igual, y se
pone al día al volver; mientras tanto aparece «Sin sincronizar» en la barra.

- Si dos equipos cambian lo mismo a la vez, queda el último cambio, y a quien pierde el suyo le sale «Cambios sustituidos». Si uno lo
  elimina y otro lo cambia, se conserva.
- Lo eliminado y lo sustituido se puede recuperar durante 30 días con «Recuperar…».
- Los favoritos, las rutas de las claves SSH y sus contraseñas, las carpetas compartidas, las opciones, los comandos programados y los
  servidores SSH confirmados son de cada equipo.
- Si alguien cambia la dirección o el usuario de una conexión, tu contraseña guardada para ella se olvida, para que no acabe en otro servidor.

Todo lo que hay en la carpeta va cifrado con la contraseña de la lista (PBKDF2-SHA256 y AES-256), menos los nombres de la lista y de los equipos, que se ven en los
nombres de los ficheros. Quien tenga la contraseña puede ver y cambiar toda la lista, así que compártela solo con gente de confianza.
Esa contraseña no se puede cambiar: para dejar fuera a alguien hay que crear otra lista, y cambiar las contraseñas de los
servidores que conociera.

## Limitaciones conocidas

- Puerta de enlace en Linux: FreeRDP no admite comillas en el usuario ni en la contraseña de la puerta. No se
  admiten las puertas que piden un segundo factor en una página web.

- Wake-on-LAN: la señal solo llega a los equipos de tu propia red, no a los que están tras un túnel, y el equipo tiene que
  tenerlo activado en la BIOS y en la tarjeta de red.
- RDP por túnel: el cliente ve una dirección local, no el nombre del equipo, y Windows puede avisar de que el
  certificado no coincide.

- **VNC no va cifrado:** úsalo en redes de confianza, por VPN o con un túnel SSH. Solo se admite la autenticación por contraseña de VNC
  (o ninguna), no VeNCrypt, RA2 de RealVNC ni la cuenta de usuario de macOS. Su portapapeles solo lleva caracteres
  de Europa occidental, sin «€».
- Si el servidor VNC no permite cambiar la resolución, la imagen se ajusta a la ventana.

- RDP: en Windows solo se comparten unidades completas; en Linux, cualquier carpeta.
- Los servidores que no admiten cambiar la resolución en caliente (anteriores a Windows 8.1 / 2012 R2) se reconectan al
  cambiar el tamaño de la ventana.
- Si el servidor tiene la directiva «Solicitar siempre la contraseña», la pedirá aunque esté guardada.

## Firma de código (code signing policy)

La [política de firma de código](CODE_SIGNING.md) (*code signing policy*) dice qué se firma, quién lo aprueba y qué datos usa la aplicación. Las
versiones publicadas hasta ahora no están firmadas.

## Licencia

Copyright (C) 2026-2027 vgege86.

RemoteConnect es software libre: se puede usar, modificar y distribuir según la [Licencia Pública General de GNU, versión 3](LICENSE).
Quien distribuya una versión modificada tiene que ofrecer también su código con esta misma licencia. Se ofrece sin ninguna garantía.

Hay un [permiso adicional](LICENSE-EXCEPTION.txt) para distribuirla con las bibliotecas que usa, aunque la licencia de alguna no sea
compatible con la GPL.

Las bibliotecas que usa conservan sus propias licencias: los textos van en `THIRD-PARTY-NOTICES.txt`, dentro de cada descarga.
Lo genera `packaging/notices.py` al empaquetar, y falla si a algún componente nuevo le falta la suya.
